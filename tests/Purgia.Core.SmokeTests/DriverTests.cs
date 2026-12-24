using static TestKit;

static class DriverTests
{
    public static void DriverUpdates()
    {
        Console.WriteLine("Driver updates:");
        var drvUpdates = Purgia.Core.SystemTools.DriverUpdates.ParseUpdates("""
            [{"Id":"6f1a","Title":"Intel - Display - 31.0.101.5590","Manufacturer":"Intel","Model":"Intel(R) Iris(R) Xe","Class":"Display","Date":"2024-06-12T00:00:00.0000000","Size":512000000}]
            """);
        var single = Purgia.Core.SystemTools.DriverUpdates.ParseUpdates("""{"Id":"aa","Title":"Realtek - Net","Manufacturer":"Realtek","Model":"","Class":"Net","Date":"","Size":1000}""");
        var drvInstalled = Purgia.Core.SystemTools.DriverUpdates.ParseInstalled("""
            [{"Device":"Old Scanner","Class":"Image","Manufacturer":"Acme","Version":"1.0","Date":"2015-03-01T00:00:00.0000000Z","Signed":false,"Inf":"oem5.inf"},
             {"Device":"Wi-Fi","Class":"Net","Manufacturer":"Intel","Version":"23.0","Date":"2026-05-01T00:00:00.0000000Z","Signed":true,"Inf":"oem9.inf"}]
            """);
        var (drvResults, drvReboot) = Purgia.Core.SystemTools.DriverUpdates.ParseInstallResult("Downloading 2 driver(s)...\nInstalling...\n{\"Results\":[{\"Id\":\"6f1a\",\"Code\":2},{\"Id\":\"aa\",\"Code\":4}],\"Reboot\":true}");
        Check(drvUpdates is [{ Class: "Display", Size: 512000000, Date.Year: 2024 }] && single is [{ Date: null }]
              && drvInstalled.Count == 2 && drvInstalled.First(d => d.Device == "Old Scanner") is { Signed: false, AgeYears: > 10 }
              && drvResults.Count == 2 && drvResults[0].Succeeded && !drvResults[1].Succeeded && drvReboot,
              "Windows Update driver list, installed drivers and install results parsed");
    }

    public static void DriverStore()
    {
        {
            Check(Purgia.Core.SystemTools.VendorDrivers.NvidiaVersion("32.0.15.6094") == "560.94" && Purgia.Core.SystemTools.VendorDrivers.NvidiaVersion("31.0.15.5222") == "552.22"
                  && Purgia.Core.SystemTools.VendorDrivers.NvidiaVersion("10.0.1") is null
                  && Purgia.Core.SystemTools.VendorDrivers.IsNewer("621.47", "560.94") && !Purgia.Core.SystemTools.VendorDrivers.IsNewer("560.94", "560.94"),
                "vendor drivers: Windows driver version maps to the NVIDIA version");
            var nvJson = """{"Success":"1","IDS":[{"downloadInfo":{"Success":"1","Name":"GeForce%20Game%20Ready%20Driver","Version":"621.47","ReleaseDateTime":"Tue Dec 01, 2026","DetailsURL":"https://www.nvidia.com/x","DownloadURL":"https://us.download.nvidia.com/Windows/621.47/621.47-desktop-win10-win11-64bit-international-dch-whql.exe","series":[{"seriesname":"GeForce%20RTX%2040%20Series","products":[{"productName":"GeForce%20RTX%204070"},{"productName":"GeForce%20RTX%204090"}]}]}}]}""";
            var nv = Purgia.Core.SystemTools.VendorDrivers.ParseNvidia(nvJson)!;
            var lap = new Purgia.Core.SystemTools.GpuInfo("NVIDIA GeForce RTX 4070 Laptop GPU", "NVIDIA", "32.0.15.6094", null, "PCI\\VEN_10DE&DEV_2860");
            var quadro = new Purgia.Core.SystemTools.GpuInfo("NVIDIA RTX A2000", "NVIDIA", "32.0.15.6094", null, "PCI\\VEN_10DE&DEV_2531");
            Check(nv.Version == "621.47" && nv.Released == new DateTime(2026, 12, 1) && nv.Name == "GeForce Game Ready Driver" && lap.IsLaptop
                  && Purgia.Core.SystemTools.VendorDrivers.Supports(nv, lap) && !Purgia.Core.SystemTools.VendorDrivers.Supports(nv, quadro)
                  && Purgia.Core.SystemTools.VendorDrivers.IsOfficialDownload(nv.DownloadUrl)
                  && !Purgia.Core.SystemTools.VendorDrivers.IsOfficialDownload("https://download.nvidia.com.evil.example/x.exe")
                  && !Purgia.Core.SystemTools.VendorDrivers.IsOfficialDownload("http://us.download.nvidia.com/x.exe")
                  && Purgia.Core.SystemTools.VendorDrivers.VendorOf("PCI\\VEN_1002&DEV_73BF", "") == "AMD" && Purgia.Core.SystemTools.VendorDrivers.VendorOf("PCI\\VEN_8086&DEV_A780", "") == "Intel",
                "vendor drivers: NVIDIA answer parsed, card support checked, only official https download servers accepted");

            var storeJson = """
                {"Packages":[
                 {"Inf":"oem10.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\nvlt.inf_amd64_a\\nvlt.inf","Provider":"NVIDIA","Class":"Display","Version":"32.0.15.5222","Boot":false,"Date":"2024-03-01T00:00:00"},
                 {"Inf":"oem11.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\nvlt.inf_amd64_b\\nvlt.inf","Provider":"NVIDIA","Class":"Display","Version":"32.0.15.6094","Boot":false,"Date":"2024-09-01T00:00:00"},
                 {"Inf":"oem12.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\usbser.inf_amd64_c\\phone.inf","Provider":"Samsung","Class":"Ports","Version":"2.17.0.0","Boot":false,"Date":"2020-01-01T00:00:00"},
                 {"Inf":"oem13.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\prn.inf_amd64_d\\prn.inf","Provider":"HP","Class":"Printer","Version":"1.0.0.0","Boot":false,"Date":"2019-01-01T00:00:00"},
                 {"Inf":"oem14.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\ext.inf_amd64_e\\ext.inf","Provider":"Realtek","Class":"Extension","Version":"1.0.0.0","Boot":false,"Date":"2022-01-01T00:00:00"},
                 {"Inf":"oem15.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\stor.inf_amd64_f\\stor.inf","Provider":"Intel","Class":"SCSIAdapter","Version":"18.0.0.0","Boot":true,"Date":"2021-01-01T00:00:00"},
                 {"Inf":"oem16.inf","Original":"C:\\Windows\\System32\\DriverStore\\FileRepository\\stor.inf_amd64_g\\stor.inf","Provider":"Intel","Class":"SCSIAdapter","Version":"19.0.0.0","Boot":true,"Date":"2023-01-01T00:00:00"}],
                 "Devices":[
                 {"Id":"PCI\\VEN_10DE&DEV_2860\\4&1","Name":"NVIDIA GeForce RTX 4070","Present":true,"Inf":"oem11.inf"},
                 {"Id":"USB\\VID_04E8&PID_6860\\R58","Name":"SAMSUNG Mobile USB Modem","Present":false,"Inf":"oem12.inf"},
                 {"Id":"PCI\\VEN_8086&DEV_A77F\\3&1","Name":"Intel RST","Present":true,"Inf":"oem16.inf"}]}
                """.Replace("\n", "").Replace("\r", "");
            var (pkgs, devs) = Purgia.Core.SystemTools.DriverStore.Parse("WARNING: something\n" + storeJson);
            var cand = Purgia.Core.SystemTools.DriverStore.Analyze(pkgs, devs, p => p.Inf == "oem10.inf" ? 900_000_000 : 1000);
            Purgia.Core.SystemTools.StoreCandidate? C(string inf) => cand.FirstOrDefault(c => c.Package.Inf == inf);
            Check(pkgs.Count == 7 && devs.Count == 3 && pkgs[0].OriginalName == "nvlt.inf"
                  && C("oem10.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.OlderVersion, Recommended: true, Size: 900_000_000 }
                  && C("oem11.inf") is null && C("oem16.inf") is null
                  && C("oem12.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.DeviceDisconnected, Recommended: false } && C("oem12.inf")!.GhostDevices.Count == 1
                  && C("oem13.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.NotUsed, Recommended: false }
                  && C("oem14.inf") is null
                  && C("oem15.inf") is { Reason: Purgia.Core.SystemTools.StoreReason.OlderVersion, Recommended: false }
                  && cand[0].Package.Inf == "oem10.inf",
                "driver store: old versions pre-selected (not boot drivers), disconnected and unused offered unchecked, drivers in use and extensions left alone");
        }
    }
}
