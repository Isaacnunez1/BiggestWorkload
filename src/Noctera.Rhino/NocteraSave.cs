using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Rhino;
using Rhino.Commands;
using Rhino.FileIO;
using Rhino.PlugIns;

[assembly: System.Runtime.InteropServices.Guid("5b7e1c2a-93d4-4f6e-8a21-0c6d9e4b7f31")]
[assembly: PlugInDescription(DescriptionType.Organization, "Noctera")]
[assembly: PlugInDescription(DescriptionType.WebSite, "https://noctera.net/")]

namespace NocteraSave
{
    /// <summary>
    /// Noctera Save: writes a copy of each open model, unsaved work and models never saved included, when Noctera asks
    /// (on the auto-save timer, or as a crash backup when its crash guard sees trouble) and, as a crash backup, on its own
    /// just before commands that often crash Rhino. Copies go to Noctera's folder, which numbers them (Tower_001.3dm,
    /// Tower_002.3dm…); your .3dm, its name and its "modified" state are never touched.
    /// </summary>
    public sealed class NocteraSavePlugIn : PlugIn
    {
        public NocteraSavePlugIn() { Instance = this; }
        public static NocteraSavePlugIn Instance { get; private set; }
        public override PlugInLoadTime LoadTime => PlugInLoadTime.AtStartup;

        protected override LoadReturnCode OnLoad(ref string errorMessage)
        {
            try { Saver.Start(); }
            catch (Exception e) { errorMessage = "Noctera Save could not start: " + e.Message; return LoadReturnCode.ErrorShowDialog; }
            return LoadReturnCode.Success;
        }

        protected override void OnShutdown() => Saver.Stop();
    }

    /// <summary>NocteraCopy: keeps a copy of the open model right now, to check the plug-in works.</summary>
    public sealed class NocteraCopyCommand : Command
    {
        public override string EnglishName => "NocteraCopy";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            var ok = Saver.WriteCopy(doc, "You asked (NocteraCopy)", false);
            return ok ? Result.Success : Result.Failure;
        }
    }

    internal static class Saver
    {
        // Commands that most often hang or crash Rhino on big models: a copy is kept just before each starts.
        private static readonly HashSet<string> Heavy = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BooleanUnion", "BooleanDifference", "BooleanIntersection", "BooleanSplit", "BooleanTwoObjects", "CreateSolid",
            "MeshBooleanUnion", "MeshBooleanDifference", "MeshBooleanIntersection", "MeshBooleanSplit",
            "Make2D", "Mesh", "QuadRemesh", "ReduceMesh", "ShrinkWrap", "Render", "Contour", "FilletEdge", "ChamferEdge",
            "Shell", "OffsetSrf", "Flow", "FlowAlongSrf", "Twist", "Bend", "Taper", "Import", "Insert", "Unroll", "Squish",
        };
        private static readonly TimeSpan BeforeHeavyGap = TimeSpan.FromMinutes(3);
        private static readonly TimeSpan HeartbeatGap = TimeSpan.FromSeconds(20);

        // Changes not yet in an auto-save copy, and not yet in a crash backup: each kind keeps its own copy of the latest work.
        private static readonly HashSet<uint> Dirty = new HashSet<uint>();
        private static readonly HashSet<uint> CrashDirty = new HashSet<uint>();
        private static readonly Dictionary<uint, DateTime> LastCopy = new Dictionary<uint, DateTime>();
        private static readonly Queue<string> Pending = new Queue<string>();
        // Models never saved, and the name each one's copies go under: "Untitled.3dm", "Untitled 2.3dm"…
        private static readonly Dictionary<uint, string> Labels = new Dictionary<uint, string>();
        private static FileSystemWatcher _watcher;
        private static System.Threading.Timer _poll;
        private static DateTime _lastBeat = DateTime.MinValue;
        private static string _folder;

        private static string Folder => _folder ?? (_folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "Rhino"));
        private static string Requests => Path.Combine(Folder, "requests");
        private static string Copies => Path.Combine(Folder, "copies");
        private static string Renames => Path.Combine(Folder, "renames");
        private static string Untitled => Path.Combine(Folder, "untitled");
        private static int Pid => System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>
        /// The name a model's copies go under: its file name, or for a model never saved, "Untitled.3dm", "Untitled 2.3dm"…
        /// so two new models, in this Rhino or another, never share one list. Each Rhino claims its names with a small
        /// file, given up when the model is saved or closed, or when that Rhino is gone.
        /// </summary>
        public static string LabelFor(RhinoDoc doc)
        {
            if (!string.IsNullOrEmpty(doc.Path)) return string.IsNullOrEmpty(doc.Name) ? Path.GetFileName(doc.Path) : doc.Name;
            var serial = doc.RuntimeSerialNumber;
            lock (Labels)
            {
                if (Labels.TryGetValue(serial, out var known)) return known;
                var me = Pid.ToString(CultureInfo.InvariantCulture) + " " + serial.ToString(CultureInfo.InvariantCulture);
                try
                {
                    Directory.CreateDirectory(Untitled);
                    for (var n = 1; n < 100; n++)
                    {
                        var label = n == 1 ? "Untitled.3dm" : "Untitled " + n.ToString(CultureInfo.InvariantCulture) + ".3dm";
                        if (Labels.ContainsValue(label)) continue;
                        var claim = Path.Combine(Untitled, label + ".txt");
                        if (File.Exists(claim))
                        {
                            var owner = File.ReadAllText(claim).Split(' ');
                            if (owner.Length > 0 && int.TryParse(owner[0], out var pid) && pid != Pid && Alive(pid)) continue;
                        }
                        File.WriteAllText(claim, me);
                        Labels[serial] = label;
                        return label;
                    }
                }
                catch (Exception) { }
                return "Untitled.3dm";
            }
        }

        private static bool Alive(int pid)
        {
            try { using (var p = System.Diagnostics.Process.GetProcessById(pid)) return !p.HasExited; }
            catch (Exception) { return false; }
        }

        private static void Release(uint serial)
        {
            lock (Labels)
            {
                if (!Labels.TryGetValue(serial, out var label)) return;
                Labels.Remove(serial);
                try { File.Delete(Path.Combine(Untitled, label + ".txt")); } catch (Exception) { }
            }
        }

        /// <summary>
        /// A model never saved was just saved under a name: tell Noctera, which moves its Untitled copies under that name,
        /// in order, so its history stays one list (Untitled_003 becomes Pavilion_003, the next copy Pavilion_004).
        /// </summary>
        private static void Named(uint serial, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string label;
            lock (Labels) if (!Labels.TryGetValue(serial, out label)) return;
            try
            {
                Directory.CreateDirectory(Renames);
                var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                File.WriteAllText(Path.Combine(Renames, id + ".part"), "from: " + label + "\nto: " + path + "\n");
                File.Move(Path.Combine(Renames, id + ".part"), Path.Combine(Renames, id + ".txt"));
                RhinoApp.WriteLine("Noctera: the copies of " + label + " now go under " + Path.GetFileName(path) + ".");
            }
            catch (Exception e) { RhinoApp.WriteLine("Noctera Save could not move the copies of " + label + ": " + e.Message); }
            Release(serial);
        }
        private static string Beat => Path.Combine(Folder, $"plugin-{System.Diagnostics.Process.GetCurrentProcess().Id}.txt");
        private static string Runtime =>
#if NET48
            "net48";
#else
            "net7";
#endif

        public static void Start()
        {
            Directory.CreateDirectory(Requests);
            Directory.CreateDirectory(Copies);

            RhinoDoc.AddRhinoObject += (s, e) => MarkDirty(e.TheObject?.Document);
            RhinoDoc.DeleteRhinoObject += (s, e) => MarkDirty(e.TheObject?.Document);
            RhinoDoc.UndeleteRhinoObject += (s, e) => MarkDirty(e.TheObject?.Document);
            RhinoDoc.ReplaceRhinoObject += (s, e) => MarkDirty(e.Document);
            RhinoDoc.ModifyObjectAttributes += (s, e) => MarkDirty(e.Document);
            RhinoDoc.LayerTableEvent += (s, e) => MarkDirty(e.Document);
            RhinoDoc.EndSaveDocument += (s, e) =>
            {
                if (e.ExportSelected || e.Document == null) return;
                lock (Dirty) { Dirty.Remove(e.Document.RuntimeSerialNumber); CrashDirty.Remove(e.Document.RuntimeSerialNumber); }
                Named(e.Document.RuntimeSerialNumber, string.IsNullOrEmpty(e.FileName) ? e.Document.Path : e.FileName);
            };
            RhinoDoc.CloseDocument += (s, e) =>
            {
                if (e.Document == null) return;
                lock (Dirty) { Dirty.Remove(e.Document.RuntimeSerialNumber); CrashDirty.Remove(e.Document.RuntimeSerialNumber); LastCopy.Remove(e.Document.RuntimeSerialNumber); }
                Release(e.Document.RuntimeSerialNumber);
            };
            RhinoDoc.EndOpenDocument += (s, e) => _lastBeat = DateTime.MinValue;
            Command.BeginCommand += BeforeCommand;
            RhinoApp.Idle += OnIdle;

            // Requests from Noctera: a watcher for speed, and a poll every few seconds in case the watcher misses one.
            _watcher = new FileSystemWatcher(Requests, "*.txt") { EnableRaisingEvents = true };
            _watcher.Created += (s, e) => Enqueue(e.FullPath);
            _watcher.Renamed += (s, e) => Enqueue(e.FullPath);
            _poll = new System.Threading.Timer(_ => { foreach (var f in SafeFiles(Requests, "*.txt")) Enqueue(f); }, null, 3000, 3000);
            WriteBeat();
            RhinoApp.WriteLine("Noctera Save is on: copies of your work go to Noctera (Create › Your projects).");
            RestoreRhinoAutoSave();
        }

        /// <summary>
        /// Plug-in 1.2.0 turned Rhino's own AutoSave off and left a note saying so. That is undone here: Rhino's AutoSave
        /// is the person's to set, so it goes back on as it was.
        /// </summary>
        private static void RestoreRhinoAutoSave()
        {
            try
            {
                var marker = Path.Combine(Folder, "rhino-autosave-was-on.txt");
                if (!File.Exists(marker)) return;
                Rhino.ApplicationSettings.FileSettings.AutoSaveEnabled = true;
                File.Delete(marker);
                RhinoApp.WriteLine("Noctera Save: Rhino's AutoSave is back on, as it was.");
            }
            catch (Exception e) { RhinoApp.WriteLine("Noctera Save: could not turn Rhino's AutoSave back on: " + e.Message); }
        }

        public static void Stop()
        {
            _poll?.Dispose();
            _watcher?.Dispose();
            try { File.Delete(Beat); } catch (Exception) { }
            lock (Labels) foreach (var serial in Labels.Keys.ToList()) Release(serial);
        }

        private static void MarkDirty(RhinoDoc doc)
        {
            if (doc == null) return;
            lock (Dirty) { Dirty.Add(doc.RuntimeSerialNumber); CrashDirty.Add(doc.RuntimeSerialNumber); }
        }

        private static bool IsDirty(RhinoDoc doc, bool crash)
        {
            lock (Dirty) return (crash ? CrashDirty : Dirty).Contains(doc.RuntimeSerialNumber);
        }

        private static void BeforeCommand(object sender, CommandEventArgs e)
        {
            var name = e.CommandEnglishName;
            if (name == null || !Heavy.Contains(name)) return;
            var doc = RhinoDoc.ActiveDoc;
            if (doc == null || !IsDirty(doc, true)) return;
            if (LastCopy.TryGetValue(doc.RuntimeSerialNumber, out var last) && DateTime.UtcNow - last < BeforeHeavyGap) return;
            WriteCopy(doc, "Before " + name, true);
        }

        private static void Enqueue(string path)
        {
            bool first;
            lock (Pending)
            {
                if (Pending.Contains(path)) return;
                first = Pending.Count == 0;
                Pending.Enqueue(path);
            }
            // Rhino's models may only be touched on its own thread: the copy is made there as soon as Rhino is free.
            if (first) RhinoApp.InvokeOnUiThread(new Action(HandleRequests));
        }

        private static void HandleRequests()
        {
            while (true)
            {
                string path;
                lock (Pending)
                {
                    if (Pending.Count == 0) return;
                    path = Pending.Dequeue();
                }
                string text;
                try
                {
                    if (!File.Exists(path)) continue;
                    text = File.ReadAllText(path);
                    File.Delete(path);
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                var reason = "Noctera asked";
                var crash = false;
                var only = new List<string>();
                var skip = new List<string>();
                foreach (var line in text.Split('\n'))
                {
                    var i = line.IndexOf(": ", StringComparison.Ordinal);
                    if (i < 0) continue;
                    var key = line.Substring(0, i).Trim().ToLowerInvariant();
                    var value = line.Substring(i + 2).Trim();
                    if (key == "reason") reason = value;
                    else if (key == "kind") crash = string.Equals(value, "crash", StringComparison.OrdinalIgnoreCase);
                    else if (key == "only") only.Add(value);
                    else if (key == "skip") skip.Add(value);
                }
                foreach (var doc in OpenDocs())
                {
                    if (only.Count > 0 && !only.Any(o => string.Equals(o, doc.Path, StringComparison.OrdinalIgnoreCase))) continue;
                    if (skip.Any(o => string.Equals(o, doc.Path, StringComparison.OrdinalIgnoreCase))) continue;
                    if (!IsDirty(doc, crash)) continue; // nothing new since the last save or copy of this kind
                    WriteCopy(doc, reason, crash);
                }
            }
        }

        private static IEnumerable<RhinoDoc> OpenDocs()
        {
            RhinoDoc[] docs = null;
            try { docs = RhinoDoc.OpenDocuments(); } catch (Exception) { }
            if (docs != null && docs.Length > 0) return docs;
            return RhinoDoc.ActiveDoc != null ? new[] { RhinoDoc.ActiveDoc } : new RhinoDoc[0];
        }

        /// <summary>
        /// Writes the whole model as it is now to Noctera's folder. Like Export, it leaves the model's own file,
        /// name and modified state as they were. The note beside the copy is written last, so Noctera never takes a half-written copy.
        /// </summary>
        public static bool WriteCopy(RhinoDoc doc, string reason, bool crash)
        {
            if (doc == null) return false;
            try
            {
                Directory.CreateDirectory(Copies);
                var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                var file = Path.Combine(Copies, id + ".3dm");
                var options = new FileWriteOptions { SuppressDialogBoxes = true, SuppressAllInput = true, IncludeHistory = true, IncludePreviewImage = true };
                if (!doc.WriteFile(file, options))
                {
                    RhinoApp.WriteLine("Noctera Save could not write a copy of this model.");
                    return false;
                }
                var name = LabelFor(doc);
                var note = new StringBuilder()
                    .Append("source: ").Append(doc.Path ?? "").Append('\n')
                    .Append("name: ").Append(name).Append('\n')
                    .Append("reason: ").Append(reason.Replace('\n', ' ')).Append('\n')
                    .Append("kind: ").Append(crash ? "crash" : "auto").Append('\n')
                    .Append("at: ").Append(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)).Append('\n')
                    .Append("rhino: ").Append(RhinoApp.Version.ToString()).Append('\n');
                File.WriteAllText(Path.Combine(Copies, id + ".part"), note.ToString());
                File.Move(Path.Combine(Copies, id + ".part"), Path.Combine(Copies, id + ".txt"));
                lock (Dirty)
                {
                    (crash ? CrashDirty : Dirty).Remove(doc.RuntimeSerialNumber);
                    LastCopy[doc.RuntimeSerialNumber] = DateTime.UtcNow;
                }
                RhinoApp.WriteLine(crash ? $"Noctera kept a crash backup of {name} ({reason})." : $"Noctera auto-saved a copy of {name} ({reason}).");
                return true;
            }
            catch (Exception e)
            {
                RhinoApp.WriteLine("Noctera Save could not write a copy: " + e.Message);
                return false;
            }
        }

        private static void OnIdle(object sender, EventArgs e)
        {
            if (DateTime.UtcNow - _lastBeat < HeartbeatGap) return;
            WriteBeat();
        }

        /// <summary>Tells Noctera this Rhino has the plug-in, and which models are open.</summary>
        private static void WriteBeat()
        {
            _lastBeat = DateTime.UtcNow;
            try
            {
                var sb = new StringBuilder()
                    .Append("pid: ").Append(System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)).Append('\n')
                    .Append("rhino: ").Append(RhinoApp.Version.ToString()).Append('\n')
                    .Append("runtime: ").Append(Runtime).Append('\n');
                foreach (var doc in OpenDocs())
                    if (!string.IsNullOrEmpty(doc.Path)) sb.Append("doc: ").Append(doc.Path).Append('\n');
                    else sb.Append("new: ").Append(LabelFor(doc)).Append('\n');
                File.WriteAllText(Beat + ".part", sb.ToString());
                if (File.Exists(Beat)) File.Delete(Beat);
                File.Move(Beat + ".part", Beat);
            }
            catch (Exception) { }
        }

        private static string[] SafeFiles(string folder, string pattern)
        {
            try { return Directory.GetFiles(folder, pattern); }
            catch (Exception) { return new string[0]; }
        }
    }
}
