// Isolated stand-in for the two application versions in test-update-handoff.ps1.
using System;
using System.IO;
using System.Threading.Tasks;
using System.Reflection;
using LumeShot.Packaging;
using Greenshot.Helpers;

[assembly:AssemblyProduct("LumeShot")]
namespace Greenshot.Base.Threading
{
    internal static class Observe { public static void FireAndLog(this Task work, string name) { Host.Pending=work; } }
}
namespace Greenshot.Helpers
{
    internal sealed class UpdateCheckResult { internal string LatestVersion; internal string Digest; }
}
class Host
{
    internal static Task Pending;
    static int Main(string[] args)
    {
        string dir=AppDomain.CurrentDomain.BaseDirectory;
        string root=new DirectoryInfo(dir).Parent.FullName;
        string version=Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
        try
        {
            if(args.Length==2)
            {
                using(var next=PreparedUpdate.Create(dir,new UpdateCheckResult{LatestVersion="1.3.1", Digest=args[1]}))
                {
                    File.Copy(args[0],next.Archive,false);
                    next.Start();
                }
                System.Threading.Thread.Sleep(420);
                return 0;
            }
            if(version=="1.3.1" && File.Exists(Path.Combine(root,"simulateExit"))) return 9;
            bool confirmed=PreparedUpdate.ConfirmStartup();
            if(Pending!=null)Pending.GetAwaiter().GetResult();
            File.WriteAllText(Path.Combine(root,"result.log"),version+" confirmed="+confirmed);
            return 0;
        }
        catch(Exception e)
        {
            File.WriteAllText(Path.Combine(root,"fixture-error.log"),e.ToString());
            return 1;
        }
    }
}
