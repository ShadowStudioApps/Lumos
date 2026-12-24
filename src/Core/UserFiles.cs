using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Prism
{
    sealed class UserTokenException : InvalidOperationException
    {
        public UserTokenException(string message, Exception inner) : base(message, inner) { }
    }

    // Runs short synchronous user-folder file I/O under a de-elevated impersonation token
    // derived from Lumos's own process token (Administrators deny-only, privileges stripped,
    // Medium integrity, TokenOwner = user SID, safe default DACL).
    // Fails closed if elevated and token setup or impersonation-level verification fails.
    static class UserFiles
    {
        const uint TokenAssignPrimary = 0x0001;
        const uint TokenDuplicate = 0x0002;
        const uint TokenImpersonate = 0x0004;
        const uint TokenQuery = 0x0008;
        const uint TokenAdjustPrivileges = 0x0020;
        const uint TokenAdjustGroups = 0x0040;
        const uint TokenAdjustDefault = 0x0080;

        const uint DisableMaxPrivilege = 0x0001;
        const uint SeGroupIntegrity = 0x00000020;

        const int TokenUserClass = 1;
        const int TokenDefaultDaclClass = 6;
        const int TokenImpersonationLevelClass = 9;
        const int TokenOwnerClass = 4;
        const int TokenElevationClass = 20;
        const int TokenIntegrityLevelClass = 25;

        const int SecurityImpersonation = 2;
        const int SecurityDelegation = 3;
        const int TokenImpersonationType = 2;

        const int GenericAll = 0x10000000;

        [StructLayout(LayoutKind.Sequential)]
        struct SidAndAttributes
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TokenMandatoryLabel
        {
            public SidAndAttributes Label;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TokenOwner
        {
            public IntPtr Owner;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TokenDefaultDacl
        {
            public IntPtr DefaultDacl;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TokenUser
        {
            public SidAndAttributes User;
        }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenThreadToken(IntPtr threadHandle, uint desiredAccess, bool openAsSelf, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInfoClass, IntPtr tokenInfo, int length, out int returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetTokenInformation(IntPtr tokenHandle, int tokenInfoClass, IntPtr tokenInfo, int length);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool CreateRestrictedToken(
            IntPtr existingTokenHandle, uint flags,
            uint disableSidCount, ref SidAndAttributes sidsToDisable,
            uint deletePrivilegeCount, IntPtr privilegesToDelete,
            uint restrictedSidCount, IntPtr sidsToRestrict,
            out IntPtr newTokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DuplicateTokenEx(
            IntPtr existingToken, uint desiredAccess, IntPtr tokenAttributes,
            int impersonationLevel, int tokenType, out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetThreadToken(IntPtr thread, IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool RevertToSelf();

        static readonly object sync = new object();
        static IntPtr cachedToken;
        static Exception cachedError;
        static bool initialized;

        [ThreadStatic]
        static int depth;

        internal static bool IsProcessElevated()
        {
            IntPtr token = IntPtr.Zero;
            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out token))
                return true; // Fail closed if we cannot inspect our own token.
            try
            {
                IntPtr buf = Marshal.AllocHGlobal(4);
                try
                {
                    int len;
                    if (GetTokenInformation(token, TokenElevationClass, buf, 4, out len) && Marshal.ReadInt32(buf) != 0)
                        return true;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { CloseHandle(token); }

            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static SecurityIdentifier ReadTokenUserSid(IntPtr token)
        {
            int needed = 0;
            GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out needed);
            if (needed <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetTokenInformation(TokenUser) failed.");
            IntPtr buf = Marshal.AllocHGlobal(needed);
            try
            {
                if (!GetTokenInformation(token, TokenUserClass, buf, needed, out needed))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetTokenInformation(TokenUser) failed.");
                var tu = (TokenUser)Marshal.PtrToStructure(buf, typeof(TokenUser));
                return new SecurityIdentifier(tu.User.Sid);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static void SetSidInfo(IntPtr token, int infoClass, SecurityIdentifier sid, bool mandatoryLabel)
        {
            byte[] sidBytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(sidBytes, 0);
            IntPtr sidPtr = Marshal.AllocHGlobal(sidBytes.Length);
            IntPtr structPtr = IntPtr.Zero;
            try
            {
                Marshal.Copy(sidBytes, 0, sidPtr, sidBytes.Length);
                if (mandatoryLabel)
                {
                    var tml = new TokenMandatoryLabel
                    {
                        Label = new SidAndAttributes { Sid = sidPtr, Attributes = SeGroupIntegrity }
                    };
                    int sz = Marshal.SizeOf(typeof(TokenMandatoryLabel));
                    structPtr = Marshal.AllocHGlobal(sz);
                    Marshal.StructureToPtr(tml, structPtr, false);
                    if (!SetTokenInformation(token, infoClass, structPtr, sz))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetTokenInformation(TokenIntegrityLevel) failed.");
                }
                else
                {
                    var owner = new TokenOwner { Owner = sidPtr };
                    int sz = Marshal.SizeOf(typeof(TokenOwner));
                    structPtr = Marshal.AllocHGlobal(sz);
                    Marshal.StructureToPtr(owner, structPtr, false);
                    if (!SetTokenInformation(token, infoClass, structPtr, sz))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetTokenInformation(TokenOwner) failed.");
                }
            }
            finally
            {
                if (structPtr != IntPtr.Zero) Marshal.FreeHGlobal(structPtr);
                Marshal.FreeHGlobal(sidPtr);
            }
        }

        static void SetDefaultDacl(IntPtr token, SecurityIdentifier userSid)
        {
            var sysSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var acl = new RawAcl(2, 3);
            acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, GenericAll, userSid, false, null));
            acl.InsertAce(1, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, GenericAll, sysSid, false, null));
            acl.InsertAce(2, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, GenericAll, adminsSid, false, null));

            byte[] aclBytes = new byte[acl.BinaryLength];
            acl.GetBinaryForm(aclBytes, 0);
            IntPtr aclPtr = Marshal.AllocHGlobal(aclBytes.Length);
            IntPtr defPtr = IntPtr.Zero;
            try
            {
                Marshal.Copy(aclBytes, 0, aclPtr, aclBytes.Length);
                var td = new TokenDefaultDacl { DefaultDacl = aclPtr };
                int sz = Marshal.SizeOf(typeof(TokenDefaultDacl));
                defPtr = Marshal.AllocHGlobal(sz);
                Marshal.StructureToPtr(td, defPtr, false);
                if (!SetTokenInformation(token, TokenDefaultDaclClass, defPtr, sz))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetTokenInformation(TokenDefaultDacl) failed.");
            }
            finally
            {
                if (defPtr != IntPtr.Zero) Marshal.FreeHGlobal(defPtr);
                Marshal.FreeHGlobal(aclPtr);
            }
        }

        static IntPtr BuildDeElevatedToken()
        {
            IntPtr procToken = IntPtr.Zero;
            IntPtr restricted = IntPtr.Zero;
            IntPtr impersonation = IntPtr.Zero;
            IntPtr adminsSidPtr = IntPtr.Zero;
            try
            {
                uint desired = TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAdjustGroups | TokenAdjustPrivileges;
                if (!OpenProcessToken(GetCurrentProcess(), desired, out procToken))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken failed.");

                SecurityIdentifier userSid = ReadTokenUserSid(procToken);
                var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var mediumSid = new SecurityIdentifier("S-1-16-8192");

                byte[] adminsBytes = new byte[adminsSid.BinaryLength];
                adminsSid.GetBinaryForm(adminsBytes, 0);
                adminsSidPtr = Marshal.AllocHGlobal(adminsBytes.Length);
                Marshal.Copy(adminsBytes, 0, adminsSidPtr, adminsBytes.Length);

                var disableAdmin = new SidAndAttributes { Sid = adminsSidPtr, Attributes = 0 };
                if (!CreateRestrictedToken(procToken, DisableMaxPrivilege, 1, ref disableAdmin, 0, IntPtr.Zero, 0, IntPtr.Zero, out restricted))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateRestrictedToken failed.");

                SetSidInfo(restricted, TokenIntegrityLevelClass, mediumSid, true);
                SetSidInfo(restricted, TokenOwnerClass, userSid, false);
                SetDefaultDacl(restricted, userSid);

                if (!DuplicateTokenEx(restricted, TokenImpersonate | TokenQuery, IntPtr.Zero,
                    SecurityImpersonation, TokenImpersonationType, out impersonation))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "DuplicateTokenEx failed.");

                VerifyImpersonationLevel(impersonation);
                IntPtr result = impersonation;
                impersonation = IntPtr.Zero;
                return result;
            }
            finally
            {
                if (adminsSidPtr != IntPtr.Zero) Marshal.FreeHGlobal(adminsSidPtr);
                if (impersonation != IntPtr.Zero) CloseHandle(impersonation);
                if (restricted != IntPtr.Zero) CloseHandle(restricted);
                if (procToken != IntPtr.Zero) CloseHandle(procToken);
            }
        }

        static void VerifyImpersonationLevel(IntPtr token)
        {
            IntPtr buf = Marshal.AllocHGlobal(4);
            try
            {
                int len;
                if (!GetTokenInformation(token, TokenImpersonationLevelClass, buf, 4, out len))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetTokenInformation(TokenImpersonationLevel) failed.");
                int level = Marshal.ReadInt32(buf);
                if (level != SecurityImpersonation && level != SecurityDelegation)
                    throw new InvalidOperationException("Unexpected impersonation level (" + level + "); refusing user-folder access.");
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static IntPtr GetTokenOrThrow()
        {
            lock (sync)
            {
                if (!initialized)
                {
                    initialized = true;
                    try
                    {
                        if (IsProcessElevated())
                            cachedToken = BuildDeElevatedToken();
                    }
                    catch (Exception ex)
                    {
                        cachedError = ex;
                    }
                }
                if (cachedError != null)
                    throw new UserTokenException("Could not de-elevate for user-folder access: " + cachedError.Message, cachedError);
                return cachedToken;
            }
        }

        public static void Run(Action action)
        {
            if (action == null) throw new ArgumentNullException("action");
            Run<object>(delegate { action(); return null; });
        }

        public static T Run<T>(Func<T> action)
        {
            if (action == null) throw new ArgumentNullException("action");
            if (depth > 0)
            {
                depth++;
                try { return action(); }
                finally { depth--; }
            }

            IntPtr token = GetTokenOrThrow();
            if (token == IntPtr.Zero)
            {
                // Not elevated: run directly.
                return action();
            }

            if (!SetThreadToken(IntPtr.Zero, token))
                throw new UserTokenException("SetThreadToken failed; refusing elevated user-folder access.",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            try
            {
                IntPtr threadToken;
                if (!OpenThreadToken(GetCurrentThread(), TokenQuery, true, out threadToken))
                    throw new UserTokenException("OpenThreadToken failed; refusing elevated user-folder access.",
                        new Win32Exception(Marshal.GetLastWin32Error()));
                try { VerifyImpersonationLevel(threadToken); }
                catch (Exception ex) { throw new UserTokenException(ex.Message, ex); }
                finally { CloseHandle(threadToken); }

                depth++;
                try { return action(); }
                finally { depth--; }
            }
            finally
            {
                if (!RevertToSelf())
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "RevertToSelf failed.");
            }
        }
    }
}
