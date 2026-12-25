using Purgia.Core.Util;
using static TestKit;

/// <summary>Shared helpers</summary>
static class UtilTests
{
    public static void Run()
    {
        Console.WriteLine("Shared helpers:");
        var piecewise = new Crc32();
        piecewise.Add("1234"u8);
        piecewise.Add("56789"u8);
        Check(Crc32.Of("123456789"u8) == 0xCBF43926 && piecewise.Value == 0xCBF43926 && Crc32.Of([]) == 0, "CRC-32, whole and in pieces");

        Csv.Write(P("t.csv"), ["Name", "Note"], [["a;b", "say \"hi\""], ["plain", null]]);
        var bytes = File.ReadAllBytes(P("t.csv"));
        Check(bytes[0] == 0xEF && File.ReadAllText(P("t.csv")) == "Name;Note\r\n\"a;b\";\"say \"\"hi\"\"\"\r\nplain;\r\n", "CSV: quotes only where needed, BOM for Excel");

        var ok = ProcessRunner.Run("dotnet", "--version", TimeSpan.FromSeconds(30));
        var missing = ProcessRunner.Run("purgia-no-such-tool.exe", "", TimeSpan.FromSeconds(5));
        Check(ok.Code == 0 && ok.Out.Trim().Length > 0 && missing.Code == -1 && missing.Err.Length > 0, "a started tool gives its output, a missing one an error");
    }
}
