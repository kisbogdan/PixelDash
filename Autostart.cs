using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace PixelDash;

/// <summary>
/// Automatikus indítás bejelentkezéskor, Feladatütemező-feladattal, „legmagasabb jogosultsággal”
/// (a LED-sávhoz rendszergazdai jog kell, így nem jön fel minden indításkor a UAC ablak).
/// A feladat létrehozásához/törléséhez egyszer rendszergazdai jóváhagyás kell.
/// </summary>
public static class Autostart
{
    const string TaskName = "PixelDash";

    public static bool IsEnabled() => RunSchtasks(["/Query", "/TN", TaskName], elevate: false) == 0;

    /// <summary>Igaz, ha sikerült (hamis, ha pl. a UAC ablakban a Nem-et választották).</summary>
    public static bool Enable(IEnumerable<string> args)
    {
        string xmlPath = Path.Combine(Path.GetTempPath(), "PixelDash.task.xml");
        File.WriteAllText(xmlPath, BuildXml(args), Encoding.Unicode);
        try
        {
            return RunSchtasks(["/Create", "/TN", TaskName, "/XML", xmlPath, "/F"], elevate: true) == 0;
        }
        finally
        {
            try { File.Delete(xmlPath); } catch { }
        }
    }

    public static bool Disable() => RunSchtasks(["/Delete", "/TN", TaskName, "/F"], elevate: true) == 0;

    static string BuildXml(IEnumerable<string> args)
    {
        string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
        string exe = SecurityElement.Escape(Environment.ProcessPath!);
        string dir = SecurityElement.Escape(AppContext.BaseDirectory.TrimEnd('\\'));
        string arguments = SecurityElement.Escape(string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>PixelDash: Pixel Matrix panel and Steam Machine LED bar</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                  <Delay>PT10S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{exe}</Command>
                  <Arguments>{arguments}</Arguments>
                  <WorkingDirectory>{dir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>schtasks futtatása; ha kell és nem vagyunk rendszergazdák, UAC-cal. Kilépési kód, -1 ha elutasították.</summary>
    static int RunSchtasks(string[] args, bool elevate)
    {
        bool runas = elevate && !SteamLedBar.IsAdmin;
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = runas,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        if (runas) psi.Verb = "runas";
        else { psi.RedirectStandardOutput = true; psi.RedirectStandardError = true; }
        foreach (var a in args) psi.ArgumentList.Add(a);

        try
        {
            using var p = Process.Start(psi)!;
            if (!runas) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); }
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception)
        {
            return -1; // a UAC ablakban a Nem-et választották
        }
    }
}
