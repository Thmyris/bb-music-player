// "Start with Windows" for C# BarkBark desktop apps. Copy unchanged into <app>\src\BarkBarkStartup.cs.
//
// Two mechanisms, because Windows treats normal and elevated exes differently at sign-in:
//   1. Standard per-user apps (Startup.IsOn / Startup.Set):
//      HKCU\Software\Microsoft\Windows\CurrentVersion\Run, also checking and clearing
//      Explorer\StartupApproved\Run so Task Manager's disabled flag cannot silently block it.
//   2. Elevated apps with requireAdministrator in app.manifest (Startup.TaskIsOn / TaskTurnOn /
//      TaskTurnOff / TaskRepair): HKCU\...\Run will not start an elevated exe without UAC, so an
//      elevated app registers a Task Scheduler logon task (RunLevel HighestAvailable) via schtasks.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace BarkBark
{
    public static class Startup
    {
        public static string DefaultArg = "/tray";
        // Under HKEY_CURRENT_USER. Tests point these at scratch keys so the real startup list is untouched.
        public static string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        static string Meta(string key, string fallback)
        {
            foreach (AssemblyMetadataAttribute a in typeof(Startup).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false))
                if (a.Key == key && !string.IsNullOrEmpty(a.Value)) return a.Value;
            return fallback;
        }

        public static string DefaultValueName { get { return Meta("BarkBark.Short", "BarkBarkApp"); } }
        public static string DefaultTaskName { get { return Meta("BarkBark.Name", DefaultValueName); } }

        public static string Command(string exe, string arg = null)
        {
            string a = arg ?? DefaultArg;
            return string.IsNullOrEmpty(a) ? ("\"" + exe + "\"") : ("\"" + exe + "\" " + a);
        }

        // ---- 1. Standard per-user apps (HKCU Run) ----

        public static bool IsOn(string exe, string valueName = null, string arg = null)
        {
            string name = valueName ?? DefaultValueName;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string v = k != null ? k.GetValue(name) as string : null;
                if (!string.Equals(v, Command(exe, arg), StringComparison.OrdinalIgnoreCase)) return false;
            }
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
            {
                byte[] state = k != null ? k.GetValue(name) as byte[] : null;
                return state == null || state.Length == 0 || (state[0] & 1) == 0;
            }
        }

        public static void Set(string exe, bool on, string valueName = null, string arg = null)
        {
            string name = valueName ?? DefaultValueName;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(name, Command(exe, arg));
                else k.DeleteValue(name, false);
            }
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                if (k != null) k.DeleteValue(name, false);
        }

        // ---- 2. Elevated apps (Task Scheduler logon task, RunLevel HighestAvailable) ----

        public static bool TaskIsOn(string taskName = null)
        {
            string output;
            return RunSchtasks("/Query /TN " + Quote(taskName ?? DefaultTaskName), out output) == 0;
        }

        public static string TaskExe(string taskName = null)
        {
            string xml;
            if (RunSchtasks("/Query /TN " + Quote(taskName ?? DefaultTaskName) + " /XML", out xml) != 0) return null;
            int a = xml.IndexOf("<Command>", StringComparison.Ordinal), b = xml.IndexOf("</Command>", StringComparison.Ordinal);
            if (a < 0 || b < a) return null;
            string cmd = xml.Substring(a + 9, b - a - 9).Trim().Trim('"');
            return System.Net.WebUtility.HtmlDecode(cmd);
        }

        public static void TaskTurnOn(string exe, string taskName = null, string appName = null, string arg = null)
        {
            string tn = taskName ?? DefaultTaskName;
            string an = appName ?? DefaultTaskName;
            string file = Path.Combine(Path.GetTempPath(), DefaultValueName + "-startup-task.xml");
            File.WriteAllText(file, TaskXml(exe, CurrentUser(), an, arg ?? DefaultArg), Encoding.Unicode);
            string output;
            if (RunSchtasks("/Create /TN " + Quote(tn) + " /XML " + Quote(file) + " /F", out output) != 0)
                throw new IOException(output.Trim().Length > 0 ? output.Trim() : "schtasks could not create the task.");
        }

        public static void TaskTurnOff(string taskName = null)
        {
            string tn = taskName ?? DefaultTaskName;
            string output;
            if (RunSchtasks("/Delete /TN " + Quote(tn) + " /F", out output) != 0 && TaskIsOn(tn))
                throw new IOException(output.Trim().Length > 0 ? output.Trim() : "schtasks could not delete the task.");
        }

        // Re-points an existing task if a portable copy of the app moved to a new folder.
        public static void TaskRepair(string exe, string taskName = null, string appName = null, string arg = null)
        {
            string now = TaskExe(taskName);
            if (now != null && !string.Equals(Path.GetFullPath(now), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase))
                TaskTurnOn(exe, taskName, appName, arg);
        }

        public static string CurrentUser()
        {
            using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                return id.Name;
        }

        public static string TaskXml(string exe, string user, string appName, string arg)
        {
            string e = SecurityElement.Escape(exe), u = SecurityElement.Escape(user);
            string dir = SecurityElement.Escape(Path.GetDirectoryName(exe) ?? "");
            string argsLine = string.IsNullOrEmpty(arg) ? "" : ("      <Arguments>" + SecurityElement.Escape(arg) + "</Arguments>\r\n");
            return
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo>\r\n" +
"    <Description>Starts " + SecurityElement.Escape(appName) + " when you sign in, with administrator rights, without asking.</Description>\r\n" +
"  </RegistrationInfo>\r\n" +
"  <Triggers>\r\n" +
"    <LogonTrigger>\r\n" +
"      <Enabled>true</Enabled>\r\n" +
"      <UserId>" + u + "</UserId>\r\n" +
"      <Delay>PT5S</Delay>\r\n" +
"    </LogonTrigger>\r\n" +
"  </Triggers>\r\n" +
"  <Principals>\r\n" +
"    <Principal id=\"Author\">\r\n" +
"      <UserId>" + u + "</UserId>\r\n" +
"      <LogonType>InteractiveToken</LogonType>\r\n" +
"      <RunLevel>HighestAvailable</RunLevel>\r\n" +
"    </Principal>\r\n" +
"  </Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
"    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
"    <IdleSettings>\r\n" +
"      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n" +
"      <RestartOnIdle>false</RestartOnIdle>\r\n" +
"    </IdleSettings>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <Hidden>false</Hidden>\r\n" +
"    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>4</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\">\r\n" +
"    <Exec>\r\n" +
"      <Command>\"" + e + "\"</Command>\r\n" +
argsLine +
"      <WorkingDirectory>" + dir + "</WorkingDirectory>\r\n" +
"    </Exec>\r\n" +
"  </Actions>\r\n" +
"</Task>\r\n";
        }

        static string Quote(string s) { return "\"" + (s ?? "").Replace("\"", "") + "\""; }

        static int RunSchtasks(string args, out string output)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default,
                StandardErrorEncoding = Encoding.Default,
            };
            using (Process p = Process.Start(psi))
            {
                System.Threading.Tasks.Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                System.Threading.Tasks.Task<string> errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    output = "schtasks did not answer.";
                    return -1;
                }
                System.Threading.Tasks.Task.WhenAll(outTask, errTask).Wait(2000);
                output = (outTask.IsCompleted ? outTask.Result : "")
                       + (errTask.IsCompleted ? errTask.Result : "");
                return p.ExitCode;
            }
        }
    }
}
