using Microsoft.Win32;

namespace StreemuPlay;

public static class DesktopReopen
{
    public const string Scheme="streemuplay-pc";
    public static string Command(string executable) {
        if(!Path.IsPathFullyQualified(executable) || executable.Contains('"') || !Path.GetFileName(executable).Equals("StreemuPlay.Host.exe",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Executável inválido.");
        return "\""+executable+"\" --open-hub"; // URI text is never passed to the executable.
    }
    public static bool Register() {
        var executable=Environment.ProcessPath;
        if(executable==null || !Path.GetFileName(executable).Equals("StreemuPlay.Host.exe",StringComparison.OrdinalIgnoreCase))return false;
        try {
            var command=Command(executable);
            using var existing=Registry.CurrentUser.OpenSubKey(@"Software\Classes\"+Scheme);
            if(existing!=null && existing.GetValue("StreemuPlayOwner") as string != "StreemuPlay")return false;
            using var root=Registry.CurrentUser.CreateSubKey(@"Software\Classes\"+Scheme);
            root.SetValue("","URL:StreemuPlay");root.SetValue("URL Protocol","");root.SetValue("StreemuPlayOwner","StreemuPlay");
            using var open=root.CreateSubKey(@"shell\open\command");open.SetValue("",command);return true;
        }catch(Exception e)when(e is UnauthorizedAccessException or System.Security.SecurityException or IOException){return false;}
    }
}
