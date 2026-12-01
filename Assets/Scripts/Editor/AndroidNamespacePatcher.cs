// Temporary workaround for the Android build error
//   "Namespace 'com.oculus.Integration' is used in multiple modules and/or libraries: :InteractionSdk:, :SDKTelemetry:, :OVRPlugin:"
// that the Gradle/AGP 9 toolchain of Unity 6.3 raises for the Meta XR SDK AARs.
//
// After Unity has generated the Gradle project (and before Gradle runs) this renames the duplicate namespace
// in the *generated copies* of the AARs (edited with the JDK's `jar` tool) (Library/Bee/Android/Prj/.../unityLibrary/libs). It never touches
// the packages in Library/PackageCache or anything in Assets. OVRPlugin keeps the original namespace.
//
// To remove it: delete this file and its .meta (Assets/Scripts/Editor/AndroidNamespacePatcher.cs).
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor.Android;
using UnityEngine;

public class AndroidNamespacePatcher : IPostGenerateGradleAndroidProject
{
    const string Tag = "[AndroidNamespacePatcher]";
    static readonly Regex PackageAttr = new Regex("package\\s*=\\s*\"([^\"]+)\"");

    public int callbackOrder => 100;

    class AarInfo
    {
        public string file;
        public string ns;
    }

    public void OnPostGenerateGradleAndroidProject(string path)
    {
        // path = the unityLibrary module; search the whole generated Gradle project (without build outputs).
        string root = Directory.GetParent(path) != null ? Directory.GetParent(path).FullName : path;

        var byNamespace = new Dictionary<string, List<AarInfo>>();
        int scanned = 0;
        foreach (string aar in Directory.GetFiles(root, "*.aar", SearchOption.AllDirectories))
        {
            if (aar.Replace('\\', '/').Contains("/build/")) continue;
            scanned++;
            string ns = ReadNamespace(aar);
            if (ns == null) continue;
            if (!byNamespace.TryGetValue(ns, out List<AarInfo> list)) byNamespace[ns] = list = new List<AarInfo>();
            list.Add(new AarInfo { file = aar, ns = ns });
        }

        int renamed = 0;
        foreach (KeyValuePair<string, List<AarInfo>> group in byNamespace)
        {
            if (group.Value.Count < 2) continue;

            // Keep the namespace on OVRPlugin (or on the first AAR if there is none); rename all the others.
            group.Value.Sort((a, b) => string.CompareOrdinal(Path.GetFileName(a.file), Path.GetFileName(b.file)));
            int keep = group.Value.FindIndex(a => Path.GetFileName(a.file).StartsWith("OVRPlugin"));
            if (keep < 0) keep = 0;

            for (int i = 0; i < group.Value.Count; i++)
            {
                if (i == keep) continue;
                AarInfo info = group.Value[i];
                string newNs = group.Key + "." + Sanitize(Path.GetFileNameWithoutExtension(info.file));
                if (Rename(info.file, group.Key, newNs)) renamed++;
            }
        }

        Debug.Log(renamed > 0
            ? $"{Tag} Renamed {renamed} duplicate AAR namespace(s) in the generated Gradle project (scanned {scanned} AAR files)."
            : $"{Tag} No duplicate AAR namespaces found (scanned {scanned} AAR files); nothing changed.");
    }

    static string ReadNamespace(string aarPath)
    {
        try
        {
            using (ZipArchive zip = ZipFile.OpenRead(aarPath))
            {
                ZipArchiveEntry entry = zip.GetEntry("AndroidManifest.xml");
                if (entry == null) return null;
                using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                {
                    Match m = PackageAttr.Match(reader.ReadToEnd());
                    return m.Success ? m.Groups[1].Value : null;
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"{Tag} Could not read {Path.GetFileName(aarPath)}: {e.Message}");
            return null;
        }
    }

    // Writes the AAR with the JDK's own `jar` tool. (Rewriting it with .NET's ZipArchive produced ZIP entries that
    // Gradle's Jetifier rejects: "invalid entry size" / "only DEFLATED entries can have EXT descriptor".)
    static bool Rename(string aarPath, string oldNs, string newNs)
    {
        string tmp = null;
        try
        {
            string text;
            using (ZipArchive zip = ZipFile.OpenRead(aarPath))
            using (var reader = new StreamReader(zip.GetEntry("AndroidManifest.xml").Open(), Encoding.UTF8))
                text = reader.ReadToEnd();

            string patched = text.Replace("package=\"" + oldNs + "\"", "package=\"" + newNs + "\"");
            if (patched == text) return false;

            string jar = FindJar();
            if (jar == null)
            {
                Debug.LogError($"{Tag} JDK 'jar' tool not found; cannot patch {Path.GetFileName(aarPath)}.");
                return false;
            }

            tmp = Path.Combine(Path.GetTempPath(), "AndroidNamespacePatcher_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            File.WriteAllText(Path.Combine(tmp, "AndroidManifest.xml"), patched, new UTF8Encoding(false));

            var psi = new System.Diagnostics.ProcessStartInfo(jar, $"uf \"{aarPath}\" -C \"{tmp}\" AndroidManifest.xml")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var proc = System.Diagnostics.Process.Start(psi))
            {
                string err = proc.StandardError.ReadToEnd();
                proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(60000) || proc.ExitCode != 0)
                {
                    Debug.LogError($"{Tag} 'jar uf' failed for {Path.GetFileName(aarPath)} (exit {(proc.HasExited ? proc.ExitCode : -1)}): {err}");
                    return false;
                }
            }
            Debug.Log($"{Tag} {Path.GetFileName(aarPath)}: namespace '{oldNs}' -> '{newNs}'");
            return true;
        }
        catch (System.Exception e)
        {
            Debug.LogError($"{Tag} Failed to patch {Path.GetFileName(aarPath)}: {e.Message}");
            return false;
        }
        finally
        {
            try { if (tmp != null && Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    static string FindJar()
    {
        string exe = Application.platform == RuntimePlatform.WindowsEditor ? "jar.exe" : "jar";
        string root = null;
        try { root = AndroidExternalToolsSettings.jdkRootPath; } catch { }
        if (string.IsNullOrEmpty(root))
            root = Path.Combine(UnityEditor.BuildPipeline.GetPlaybackEngineDirectory(UnityEditor.BuildTarget.Android, UnityEditor.BuildOptions.None), "OpenJDK");
        string jar = Path.Combine(root, "bin", exe);
        return File.Exists(jar) ? jar : null;
    }

    // Java package segment: lower-case letters and digits, must not start with a digit.
    static string Sanitize(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name.ToLowerInvariant())
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
        if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, 'm');
        return sb.ToString();
    }
}
