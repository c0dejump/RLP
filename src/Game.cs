using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace RLProfils
{
    /// <summary>What can be seen of the game: no process, a process without a window (starting or exiting), or its window.</summary>
    public enum Presence { None, Process, Window }

    /// <summary>The game itself: see whether it runs, ask it to close, launch it. Nothing else.</summary>
    public static class Game
    {
        public static Func<Presence> Look = () =>
        {
            var seen = Presence.None;
            foreach (var p in Process.GetProcessesByName("RocketLeague"))
                using (p)
                {
                    if (seen == Presence.None) seen = Presence.Process;
                    try { if (p.MainWindowHandle != IntPtr.Zero) seen = Presence.Window; }
                    catch (InvalidOperationException) { } // exited in the meantime
                }
            return seen;
        };

        public static bool IsRunning() { return Look() != Presence.None; }

        /// <summary>Same effect as the window's close button. Never a forced kill.</summary>
        public static bool AskToClose()
        {
            bool asked = false;
            foreach (var p in Process.GetProcessesByName("RocketLeague")) using (p) asked |= p.CloseMainWindow();
            return asked;
        }

        public static Action<Account> Launch = account =>
            Process.Start(account.Epic ? "com.epicgames.launcher://apps/Sugar?action=launch&silent=true" : "steam://rungameid/252950");
    }

    public sealed class Account
    {
        public string Id, Folder;
        public bool Epic;

        public string[] Files()
        {
            return Directory.GetFiles(Folder, Id + "*.save").Where(f => GameFiles.IdOf(f) == Id).ToArray();
        }

        public DateTime LastWrite() { return Files().Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max(); }

        public override string ToString()
        {
            return (Epic ? "Epic" : "Steam") + " · " + (Id.Length > 6 ? Id.Substring(0, 6) + "…" : Id) + " · played " + LastWrite().ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>A save read from disk.</summary>
    public sealed class Loaded
    {
        public string Path;
        public byte[] Bytes;
        public SaveFile Save;
        public DateTime Modified;
        public bool Touched; // we changed the file on disk
    }

    public static class GameFiles
    {
        const int BackupsKept = 20;
        const int ReplaceTries = 10, WriteTries = 30, RetryDelay = 100; // 1 s of replacing, then 2 s of writing in place

        /// <summary>&lt;id&gt;.save, &lt;id&gt;_1.save, &lt;id&gt;_2.save: the game writes to one, then the other.</summary>
        public static string IdOf(string path)
        {
            var m = Regex.Match(System.IO.Path.GetFileName(path), @"^([0-9A-Za-z-]+?)(_\d{1,2})?\.save$", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>The Documents folder may have been moved to OneDrive: look everywhere the game may have written.</summary>
        public static IEnumerable<string> DefaultRoots()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var documents = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), System.IO.Path.Combine(home, "Documents") };
            foreach (string v in new[] { "OneDrive", "OneDriveConsumer" })
            {
                string dir = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(dir)) documents.Add(System.IO.Path.Combine(dir, "Documents"));
            }
            return documents.Where(d => d.Length > 0).Select(d => System.IO.Path.Combine(d, @"My Games\Rocket League\TAGame")).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        public static List<Account> Accounts(IEnumerable<string> roots)
        {
            var list = new List<Account>();
            foreach (string root in roots)
                foreach (bool epic in new[] { true, false })
                {
                    string dir = System.IO.Path.Combine(root, epic ? "SaveDataEpic" : "SaveData", "DBE_Production");
                    if (!Directory.Exists(dir)) continue;
                    foreach (string id in Directory.GetFiles(dir, "*.save").Select(IdOf).Where(i => i != null).Distinct())
                        list.Add(new Account { Id = id, Folder = dir, Epic = epic });
                }
            return list.OrderByDescending(a => a.LastWrite()).ToList();
        }

        // ------------------------------------------------------------ disk access

        static bool IsDiskError(Exception e) { return e is IOException || e is UnauthorizedAccessException; }

        static byte[] ReadShared(string path)
        {
            for (int attempt = 1; ; attempt++)
                try
                {
                    using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var m = new MemoryStream();
                        f.CopyTo(m);
                        return m.ToArray();
                    }
                }
                catch (Exception e)
                {
                    if (!IsDiskError(e) || e is FileNotFoundException || attempt == 5) throw;
                    Thread.Sleep(50);
                }
        }

        static bool Contains(string path, byte[] bytes)
        {
            try { return ReadShared(path).SequenceEqual(bytes); }
            catch (Exception e) { if (IsDiskError(e)) return false; throw; }
        }

        /// <summary>
        /// Gives a save new content. OneDrive opens a save right after every change to upload it, and until it is done
        /// Windows refuses to replace the file (error 1175) but still lets us write into it. So: replace it in one go
        /// if possible, keep trying for a moment, then write in place.
        /// </summary>
        static void Write(Loaded file, byte[] bytes, bool restoring)
        {
            string temp = file.Path + ".rlprofils.tmp";
            bool ready = false;
            try
            {
                for (int attempt = 1; ; attempt++)
                    try
                    {
                        bool exists = File.Exists(file.Path);
                        if (!restoring)
                        {
                            if (Game.IsRunning()) throw new UserError("Rocket League just opened. Nothing was modified.");
                            if (!file.Touched && exists && !ReadShared(file.Path).SequenceEqual(file.Bytes)) throw new UserError("The save changed in the meantime. Nothing was modified, try again.");
                        }
                        if (attempt <= ReplaceTries && exists)
                        {
                            if (!ready) File.WriteAllBytes(temp, bytes);
                            ready = true;
                            File.Replace(temp, file.Path, null, true);
                            file.Touched = true;
                        }
                        else
                            using (var f = new FileStream(file.Path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                            {
                                file.Touched = true;
                                f.Write(bytes, 0, bytes.Length);
                                f.SetLength(bytes.Length);
                                f.Flush(true);
                            }
                        return;
                    }
                    catch (Exception e)
                    {
                        if (!IsDiskError(e)) throw;
                        if (!File.Exists(file.Path)) file.Touched = true; // a failed replacement can leave the file missing
                        if (attempt == WriteTries) throw;
                        Thread.Sleep(RetryDelay);
                    }
            }
            finally
            {
                for (int attempt = 1; attempt <= 5; attempt++)
                    try { File.Delete(temp); break; }
                    catch (Exception e) { if (!IsDiskError(e)) throw; Thread.Sleep(RetryDelay); } // a leftover is harmless
            }
        }

        /// <summary>The account's readable saves, oldest to newest.</summary>
        public static List<Loaded> Load(Account account)
        {
            var good = new List<Loaded>();
            DateTime newestBad = DateTime.MinValue;
            string why = null;
            foreach (string path in account.Files())
            {
                DateTime modified = File.GetLastWriteTimeUtc(path);
                try
                {
                    byte[] bytes = ReadShared(path);
                    var save = SaveFile.Parse(bytes);
                    // If we can't write the file back byte for byte, we don't understand it well enough to touch it.
                    if (!save.Build().SequenceEqual(bytes)) throw new InvalidDataException("unknown format");
                    good.Add(new Loaded { Path = path, Bytes = bytes, Save = save, Modified = modified });
                }
                catch (Exception e)
                {
                    if (e is OutOfMemoryException) throw;
                    if (modified > newestBad) { newestBad = modified; why = e.Message; }
                }
            }
            if (good.Count == 0 || newestBad > good.Max(g => g.Modified))
                throw new UserError(why == null ? "No save found for this account." : "The game's save can't be read (" + why + "). Nothing was modified.");
            return good.OrderBy(g => g.Save.Tick).ThenBy(g => g.Modified).ToList();
        }

        /// <summary>
        /// Writes the settings to all of the account's saves, so that the result doesn't depend on which one the
        /// game picks. Either everything goes through or nothing changes.
        /// </summary>
        public static void Apply(Account account, Settings settings, bool shared, string backupRoot)
        {
            if (Game.IsRunning()) throw new UserError("Rocket League is open: it would overwrite the settings when closing.");
            var files = Load(account);
            var outputs = files.Select(f => Rewrite(f, settings, shared)).ToList();

            string backup = System.IO.Path.Combine(backupRoot, DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(backup);
            foreach (var f in files) File.WriteAllBytes(System.IO.Path.Combine(backup, System.IO.Path.GetFileName(f.Path)), f.Bytes);

            try
            {
                for (int i = 0; i < files.Count; i++)
                {
                    Write(files[i], outputs[i], false);
                    if (!Contains(files[i].Path, outputs[i])) throw new IOException("read back differently");
                }
            }
            catch (Exception e)
            {
                foreach (var f in files.Where(x => x.Touched))
                    try { if (!Contains(f.Path, f.Bytes)) Write(f, f.Bytes, true); }
                    catch (Exception) { throw new UserError("Writing was interrupted. Copy the files from this folder back into the game's folder yourself: " + backup); }
                if (e is UserError) throw;
                throw new UserError("Another app (often OneDrive) is still using the game's save. Your settings haven't changed, try again in a few seconds. (code " + e.HResult.ToString("X8") + ")");
            }

            foreach (string old in Directory.GetDirectories(backupRoot).OrderByDescending(d => d).Skip(BackupsKept))
                try { Directory.Delete(old, true); } catch (Exception e) { if (!IsDiskError(e)) throw; }
        }

        static byte[] Rewrite(Loaded file, Settings settings, bool shared)
        {
            var save = SaveFile.Parse(file.Bytes);
            var changed = new Dictionary<int, byte[]>();
            foreach (var o in settings.Objects)
            {
                var target = save.Find(o.Key);
                if (target == null) continue;
                target.Data = Prop.BuildObject(Settings.Merge(o.Value, Prop.ParseObject(target.Data), shared));
                changed[save.Objects.IndexOf(target)] = target.Data;
            }
            if (changed.Count == 0) throw new UserError("This account has none of this profile's settings. Launch the game once, then try again.");

            byte[] output = save.Build();
            var before = SaveFile.Parse(file.Bytes);
            var after = SaveFile.Parse(output);
            bool same = before.Root.SequenceEqual(after.Root) && before.Objects.Count == after.Objects.Count;
            for (int i = 0; same && i < before.Objects.Count; i++)
                same = before.Objects[i].Type == after.Objects[i].Type && before.Objects[i].Index == after.Objects[i].Index
                    && after.Objects[i].Data.SequenceEqual(changed.ContainsKey(i) ? changed[i] : before.Objects[i].Data);
            if (!same) throw new UserError("The check before writing failed. Nothing was modified.");
            return output;
        }
    }

    public sealed class Profile
    {
        public string Id = Guid.NewGuid().ToString("N"), Name;
        public bool Shared; // comes from a code or an exported file
        public DateTime Created = DateTime.UtcNow;
        public Settings Settings;
    }

    /// <summary>
    /// Profiles on disk. Folder names and JSON keys are still the French ones of the first version, on purpose:
    /// renaming them would lose the profiles people already have.
    /// </summary>
    public sealed class ProfileStore
    {
        public readonly string Root;
        public string Backups { get { return Path.Combine(Root, "sauvegardes"); } }
        string Folder { get { return Path.Combine(Root, "profils"); } }

        public ProfileStore(string root)
        {
            Root = root;
            Directory.CreateDirectory(Folder);
            Directory.CreateDirectory(Backups);
        }

        public List<Profile> All()
        {
            var list = new List<Profile>();
            foreach (string file in Directory.GetFiles(Folder, "*.json"))
                try
                {
                    var j = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.DeserializeObject(File.ReadAllText(file));
                    var s = new Settings();
                    foreach (var o in (Dictionary<string, object>)j["objets"])
                        if (Settings.AllClasses.Contains(o.Key)) s.Objects[o.Key] = Prop.ParseObject(Convert.FromBase64String((string)o.Value));
                    if (s.Objects.Count == 0) continue;
                    list.Add(new Profile
                    {
                        Id = Path.GetFileNameWithoutExtension(file), Name = ShareCode.CleanName((string)j["nom"]), Shared = (bool)j["recu"],
                        Created = new DateTime(long.Parse((string)j["cree"]), DateTimeKind.Utc), Settings = s
                    });
                }
                catch (Exception) { } // one damaged file must not prevent using the others
            return list.OrderBy(p => p.Created).ToList();
        }

        public void Save(Profile p)
        {
            var j = new Dictionary<string, object> {
                { "nom", p.Name }, { "recu", p.Shared }, { "cree", p.Created.Ticks.ToString() },
                { "objets", p.Settings.Objects.ToDictionary(o => o.Key, o => (object)Convert.ToBase64String(Prop.BuildObject(o.Value))) } };
            string path = Path.Combine(Folder, p.Id + ".json"), temp = path + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer { MaxJsonLength = 1 << 26 }.Serialize(j));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }

        public void Delete(Profile p) { File.Delete(Path.Combine(Folder, p.Id + ".json")); }
    }
}
