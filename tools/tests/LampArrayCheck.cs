using System;
using System.ComponentModel;
using System.Linq;
using Prism;

// The only SetFeature in this check selects the starting lamp for attribute reads.
static class LampArrayCheck
{
    private const ushort LightingPage = 0x59;
    private const ushort LampArrayUsage = 0x01;
    private const ushort ArrayAttributes = 0x02;
    private const ushort LampCount = 0x03;
    private const ushort ArrayKind = 0x07;
    private const ushort MinUpdateInterval = 0x08;
    private const ushort AttributesRequest = 0x20;
    private const ushort LampId = 0x21;
    private const ushort AttributesResponse = 0x22;
    private const ushort PositionX = 0x23, PositionY = 0x24, PositionZ = 0x25;
    private const ushort RedLevels = 0x28, GreenLevels = 0x29, BlueLevels = 0x2A, IntensityLevels = 0x2B;
    private const ushort MultiUpdate = 0x50, RangeUpdate = 0x60, ArrayControl = 0x70;

    static int Main()
    {
        var collections = HidDevice.EnumerateAll().Where(
            info => info.UsagePage == LightingPage && info.Usage == LampArrayUsage).ToList();
        Console.WriteLine("LampArray collections: {0}", collections.Count);
        bool failed = false;
        foreach (var info in collections)
        {
            Console.WriteLine(info);
            Console.WriteLine("  {0}", info.Path);
            try
            {
                failed |= !Probe(info);
            }
            catch (Win32Exception ex)
            {
                PrintError("Probe", ex);
                failed = true;
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine("  Probe failed: {0}", ex.Message);
                failed = true;
            }
        }
        return failed ? 1 : 0;
    }

    private static bool Probe(HidDeviceInfo info)
    {
        HidDevice device = null;
        try
        {
            device = HidDevice.Open(info);
            Console.WriteLine("  Read/write open: OK");
        }
        catch (Win32Exception ex)
        {
            PrintError("Read/write open", ex);
        }

        using (device)
        using (var descriptor = HidDevice.ReadFeatureDescriptor(info))
        {
            PrintReports(descriptor, ArrayAttributes, "LampArrayAttributes");
            PrintReports(descriptor, AttributesRequest, "LampAttributesRequest");
            PrintReports(descriptor, AttributesResponse, "LampAttributesResponse");
            PrintReports(descriptor, MultiUpdate, "LampMultiUpdate");
            PrintReports(descriptor, RangeUpdate, "LampRangeUpdate");
            PrintReports(descriptor, ArrayControl, "LampArrayControl");
            if (device == null) return false;

            var countField = FindValue(descriptor, ArrayAttributes, LampCount);
            var kind = FindValue(descriptor, ArrayAttributes, ArrayKind);
            var interval = FindValue(descriptor, ArrayAttributes, MinUpdateInterval);
            byte[] attributes = device.GetFeature(countField.ReportId);
            long count = descriptor.ReadValue(attributes, countField, LampCount);
            Console.WriteLine("  Lamp count: {0}; array kind: 0x{1:X}; minimum update interval: {2} us",
                count, descriptor.ReadValue(attributes, kind, ArrayKind),
                descriptor.ReadValue(attributes, interval, MinUpdateInterval));
            if (count < 0) throw new InvalidOperationException("The lamp count is negative.");
            if (count == 0) return true;

            var responseId = FindValue(descriptor, AttributesResponse, LampId);
            var x = FindValue(descriptor, AttributesResponse, PositionX);
            var y = FindValue(descriptor, AttributesResponse, PositionY);
            var z = FindValue(descriptor, AttributesResponse, PositionZ);
            var red = FindValue(descriptor, AttributesResponse, RedLevels);
            var green = FindValue(descriptor, AttributesResponse, GreenLevels);
            var blue = FindValue(descriptor, AttributesResponse, BlueLevels);
            var intensity = FindValue(descriptor, AttributesResponse, IntensityLevels);

            var request = FindValue(descriptor, AttributesRequest, LampId);
            if (descriptor.Values.Count(field => field.ReportId == request.ReportId) != 1 ||
                descriptor.Buttons.Any(field => field.ReportId == request.ReportId) ||
                (request.IsRange != 0 && request.UsageMin != request.UsageMax))
                throw new InvalidOperationException("The attribute request shares its feature report with other fields.");

            HidDevice.FeatureDescriptor.ValidateValue(request, count - 1, LampId);
            HidDevice.FeatureDescriptor.ValidateValue(responseId, count - 1, LampId);
            device.SetFeature(descriptor.BuildValueReport(request, LampId, 0));
            for (long lamp = 0; lamp < count; lamp++)
            {
                byte[] response = device.GetFeature(responseId.ReportId);
                long actual = descriptor.ReadValue(response, responseId, LampId);
                if (actual != lamp)
                    throw new InvalidOperationException(string.Format("Expected lamp {0}, received lamp {1}.", lamp, actual));
                Console.WriteLine("  Lamp {0}: position ({1}, {2}, {3}) um; levels R={4} G={5} B={6} intensity={7}",
                    lamp, descriptor.ReadValue(response, x, PositionX), descriptor.ReadValue(response, y, PositionY),
                    descriptor.ReadValue(response, z, PositionZ), descriptor.ReadValue(response, red, RedLevels),
                    descriptor.ReadValue(response, green, GreenLevels), descriptor.ReadValue(response, blue, BlueLevels),
                    descriptor.ReadValue(response, intensity, IntensityLevels));
            }
            return true;
        }
    }

    private static HidDevice.FeatureValue FindValue(HidDevice.FeatureDescriptor descriptor, ushort collection, ushort usage)
    {
        var matches = descriptor.Values.Where(field => field.UsagePage == LightingPage && field.IsAlias == 0 &&
            field.HasUsage(usage) && descriptor.IsInCollection(field.LinkCollection, LightingPage, collection)).ToArray();
        if (matches.Length != 1 || matches[0].BitSize == 0 || matches[0].BitSize > 32 ||
            (matches[0].ReportCount != 1 && matches[0].IsRange == 0))
            throw new InvalidOperationException(string.Format(
                "Expected one scalar usage 0x{0:X2} in feature collection 0x{1:X2}.", usage, collection));
        return matches[0];
    }

    private static void PrintReports(HidDevice.FeatureDescriptor descriptor, ushort collection, string name)
    {
        var ids = descriptor.Values.Where(field => descriptor.IsInCollection(field.LinkCollection, LightingPage, collection))
            .Select(field => field.ReportId)
            .Concat(descriptor.Buttons.Where(field => descriptor.IsInCollection(field.LinkCollection, LightingPage, collection))
                .Select(field => field.ReportId))
            .Distinct().OrderBy(id => id).Select(id => string.Format("0x{0:X2}", id)).ToArray();
        Console.WriteLine("  {0} feature report ID: {1}", name, ids.Length == 0 ? "absent" : string.Join(", ", ids));
    }

    private static void PrintError(string operation, Win32Exception ex)
    {
        Console.WriteLine("  {0} failed (Win32 {1}): {2}", operation, ex.NativeErrorCode,
            new Win32Exception(ex.NativeErrorCode).Message);
    }
}
