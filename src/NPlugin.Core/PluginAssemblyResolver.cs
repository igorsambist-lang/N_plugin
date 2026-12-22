using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace NPlugin.Core;

/// <summary>Resolves package-local dependencies for Revit versions using .NET Framework.</summary>
public static class PluginAssemblyResolver
{
    private static readonly object Gate = new object();
    private static readonly HashSet<string> Directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "NPlugin", "NPlugin.Core", "NPlugin.UI", "System.Text.Json", "System.Text.Encodings.Web", "System.Threading.Tasks.Extensions",
        "System.Runtime.CompilerServices.Unsafe", "System.Memory", "System.Buffers", "System.Numerics.Vectors", "System.ValueTuple",
        "Microsoft.Bcl.AsyncInterfaces", "ClosedXML", "ClosedXML.Parser", "DocumentFormat.OpenXml", "DocumentFormat.OpenXml.Framework",
        "ExcelNumberFormat", "RBush", "SixLabors.Fonts"
    };

    public static void Install(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        directory = Path.GetFullPath(directory);
        lock (Gate)
        {
            if (Directories.Count == 0) AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            Directories.Add(directory);
        }
    }

    private static Assembly Resolve(object sender, ResolveEventArgs args)
    {
        var requested = new AssemblyName(args.Name);
        if (!Allowed.Contains(requested.Name)) return null;
        var requesting = args.RequestingAssembly?.GetName();
        string requesterPath = null;
        if (args.RequestingAssembly != null)
        {
            try { requesterPath = Path.GetDirectoryName(args.RequestingAssembly.Location); }
            catch (NotSupportedException) { return null; }
        }
        else if (!requested.Name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) && requested.Name != "Microsoft.Bcl.AsyncInterfaces")
            return null;
        lock (Gate)
        {
            foreach (var directory in Directories)
            {
                if (requesting != null && !string.Equals(requesterPath, directory, StringComparison.OrdinalIgnoreCase))
                {
                    if (!Allowed.Contains(requesting.Name)) continue;
                    var requestingFile = Path.Combine(directory, requesting.Name + ".dll");
                    if (!File.Exists(requestingFile) || !CompatibleIdentity(requesting, AssemblyName.GetAssemblyName(requestingFile))) continue;
                }
                var candidate = Path.Combine(directory, requested.Name + ".dll");
                if (!File.Exists(candidate)) continue;
                var actual = AssemblyName.GetAssemblyName(candidate);
                if (!CompatibleIdentity(requested, actual)) continue;
                try { return Assembly.LoadFrom(candidate); }
                catch (Exception ex) { Log.Warn("Не удалось загрузить зависимость " + requested.Name + ": " + ex.Message); }
            }
        }
        return null;
    }

    private static bool CompatibleIdentity(AssemblyName requested, AssemblyName actual)
    {
        if (SameIdentity(requested, actual)) return true;
        return requested.Name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(requested.Name, actual.Name, StringComparison.OrdinalIgnoreCase) &&
               requested.Version != null && actual.Version != null &&
               (requested.Version.Major == actual.Version.Major && requested.Version.Minor == actual.Version.Minor ||
                requested.Name == "System.Runtime.CompilerServices.Unsafe") &&
               actual.Version.CompareTo(requested.Version) >= 0 &&
               (requested.GetPublicKeyToken() ?? Array.Empty<byte>()).SequenceEqual(actual.GetPublicKeyToken() ?? Array.Empty<byte>());
    }

    private static bool SameIdentity(AssemblyName requested, AssemblyName actual)
    {
        return string.Equals(requested.Name, actual.Name, StringComparison.OrdinalIgnoreCase) &&
               (requested.Version == null || requested.Version == actual.Version) &&
               (requested.GetPublicKeyToken() ?? Array.Empty<byte>()).SequenceEqual(actual.GetPublicKeyToken() ?? Array.Empty<byte>());
    }
}
