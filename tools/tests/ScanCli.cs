using System;
using Prism;

// Console version of the device scan, for checking results without the UI.
static class ScanCli
{
    static void Main()
    {
        foreach (var i in Scanner.Run())
            Console.WriteLine("[{0}] {1} | {2} | {3}", i.Support, i.Category, i.Name, i.Note);
    }
}
