using System.Text.Json;
using YingchuiWindowsHost.Display;
using YingchuiWindowsHost.Hosting;

namespace YingchuiWindowsHost.Diagnostics;

public static class MultiDisplayProbe
{
    public static async Task<int> RunAsync(HostSettings settings, HostLog log, string directory)
    {
        var results = new List<object>();
        foreach (var target in CaptureTargets.Enumerate())
        {
            int status = await CaptureProbe.RunAsync(settings, log, directory, target);
            if (status != 0) return status;
            string file = "capture-" + (target.ID == "overview" || target.ID == "native" ? target.ID : new string(target.ID.Where(char.IsAsciiDigit).ToArray())) + ".json";
            File.Copy(Path.Combine(directory, "capture-probe.json"), Path.Combine(directory, file), true);
            results.Add(new { target = target.ID, title = target.Title, sourceScreens = target.Displays.Count, status, evidence = file });
        }
        File.WriteAllText(Path.Combine(directory, "multidisplay-probe.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}
