using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace NPlugin.Navisworks.Runner;

internal static class Program
{
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += ResolveNavisworksAssembly;
        return RunnerApplication.Run(args);
    }

    private static Assembly ResolveNavisworksAssembly(object sender, ResolveEventArgs args)
    {
        var requested = new AssemblyName(args.Name);
        var installDirectory = Environment.GetEnvironmentVariable("NPLUGIN_NAVISWORKS_DIR");
        if (string.IsNullOrWhiteSpace(installDirectory))
            installDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Autodesk", "Navisworks Manage 2025");
        var candidate = Path.Combine(installDirectory, requested.Name + ".dll");
        return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
    }
}

internal static class RunnerApplication
{
    internal static int Run(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--verify-report") return VerifyReport(args);
        if (args.Length != 1 || !File.Exists(args[0]))
        {
            Console.Error.WriteLine("Usage: NPlugin.Navisworks.Runner.exe <request.json>");
            return 64;
        }

        try
        {
            using (var application = new Autodesk.Navisworks.Api.Automation.NavisworksApplication())
            {
                application.DisableProgress();
                application.AddPluginAssembly(typeof(NPlugin.Navisworks2025.ClashAutomationAddIn).Assembly.Location);
                return application.ExecuteAddInPlugin(NPlugin.Navisworks2025.ClashAutomationAddIn.PluginId,
                    new[] { Path.GetFullPath(args[0]) });
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 70;
        }
    }

    private static int VerifyReport(string[] args)
    {
        try
        {
            var report = NPlugin.Core.Clash.NavisworksClashReportReader.Load(args[1]);
            var results = report.Tests.SelectMany(test => test.Results).ToList();
            var selected = args.Length > 2 ? results.FirstOrDefault(result => result.Guid == args[2]) : results.FirstOrDefault();
            Console.WriteLine(NPlugin.Core.Json.Serialize(new
            {
                report.ProjectId,
                report.RunId,
                Tests = report.Tests.Count,
                Results = results.Count,
                GroupedResults = results.Count(result => !string.IsNullOrWhiteSpace(result.GroupName)),
                Status = selected?.Status ?? "",
                Comments = selected?.Comments.Count ?? 0,
                Author = selected?.Comments.LastOrDefault()?.Author ?? "",
                TestId = report.Tests.FirstOrDefault()?.TestId ?? "",
            }));
            return args.Length > 2 && selected == null ? 3 : 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 2;
        }
    }
}
