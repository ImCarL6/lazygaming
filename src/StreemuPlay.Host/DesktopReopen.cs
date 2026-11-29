using Microsoft.Win32;

namespace StreemuPlay;

public static class DesktopReopen
{
    public const string Scheme="streemuplay-pc";
    public const string ClassesPath=@"Software\Classes";
    const string Owner="StreemuPlay", OwnerValue="StreemuPlayOwner";
    public static string Command(string executable) {
        if(!Path.IsPathFullyQualified(executable) || executable.Contains('"') || !Path.GetFileName(executable).Equals("StreemuPlay.Host.exe",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Executável inválido.");
        return "\""+executable+"\" --open-hub"; // URI text is never passed to the executable.
    }
    public static bool Register() => Register(Environment.ProcessPath, ClassesPath);
    // classesPath e executable são injetáveis para os testes (chave isolada em HKCU).
    public static bool Register(string? executable, string classesPath) {
        if(executable==null || !Path.GetFileName(executable).Equals("StreemuPlay.Host.exe",StringComparison.OrdinalIgnoreCase))return false;
        try {
            var command=Command(executable);
            using var existing=Registry.CurrentUser.OpenSubKey(classesPath+@"\"+Scheme);
            if(existing!=null && existing.GetValue(OwnerValue) as string != Owner)return false;
            using var root=Registry.CurrentUser.CreateSubKey(classesPath+@"\"+Scheme);
            root.SetValue("","URL:"+Brand.Name);root.SetValue("URL Protocol","");root.SetValue(OwnerValue,Owner);
            using var open=root.CreateSubKey(@"shell\open\command");open.SetValue("",command);
            RegisterLegacyAlias(command,classesPath);
            return true;
        }catch(Exception e)when(e is UnauthorizedAccessException or System.Security.SecurityException or IOException){return false;}
    }
    // O app da TV de versões anteriores abre o protocolo antigo (LegacyNames.ProtocolScheme) para reabrir a Central no PC.
    // O alias aponta para este executável, mas só quando é nosso: chave ausente (cria), ou dona o produto anterior ou
    // este (reaponta). Chave de outro programa nunca é tocada.
    static void RegisterLegacyAlias(string command, string classesPath) {
        try {
            var path=classesPath+@"\"+LegacyNames.ProtocolScheme;
            using(var existing=Registry.CurrentUser.OpenSubKey(path)) {
                if(existing!=null) {
                    var legacyOwner=existing.GetValue(LegacyNames.ProtocolOwnerValue) as string;
                    var currentOwner=existing.GetValue(OwnerValue) as string;
                    if(legacyOwner!=LegacyNames.ProtocolOwner && currentOwner!=Owner)return;
                }
            }
            using var root=Registry.CurrentUser.CreateSubKey(path);
            root.SetValue("","URL:"+Brand.Name);root.SetValue("URL Protocol","");root.SetValue(OwnerValue,Owner);
            if(root.GetValue(LegacyNames.ProtocolOwnerValue) is string)root.SetValue(LegacyNames.ProtocolOwnerValue,LegacyNames.ProtocolOwner);
            using var open=root.CreateSubKey(@"shell\open\command");open.SetValue("",command);
        }catch(Exception e)when(e is UnauthorizedAccessException or System.Security.SecurityException or IOException){}
    }
}
