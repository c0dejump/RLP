using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RLProfils
{
    /// <summary>Everything runs on saves made up here, never on the game's own.</summary>
    public static class Tests
    {
        static int passed, failed;
        static string work;

        static void Check(bool ok, string what)
        {
            if (ok) passed++; else failed++;
            Console.WriteLine((ok ? "  ok     " : "  FAILED ") + what);
        }

        static string Fails(Action a)
        {
            try { a(); return null; } catch (UserError e) { return e.Message; }
        }

        // ------------------------------------------------------------ fixtures

        static Prop F(string n, float v) { return new Prop { Name = n, Type = "FloatProperty", Raw = BitConverter.GetBytes(v) }; }
        static Prop I(string n, int v) { return new Prop { Name = n, Type = "IntProperty", Raw = BitConverter.GetBytes(v) }; }
        static Prop B(string n, bool v) { return new Prop { Name = n, Type = "BoolProperty", Raw = new[] { (byte)(v ? 1 : 0) } }; }
        static Prop N(string n, string v) { return new Prop { Name = n, Type = "NameProperty", Raw = Prop.StringBytes(v) }; }
        static Prop S(string n, string v) { return new Prop { Name = n, Type = "StrProperty", Raw = Prop.StringBytes(v) }; }
        static Prop E(string n, string t, string v) { return new Prop { Name = n, Type = "ByteProperty", Extra = t, Raw = Prop.StringBytes(v) }; }
        static Prop T(string n, string t, params Prop[] kids) { return new Prop { Name = n, Type = "StructProperty", Extra = t, Kids = kids.ToList() }; }
        static Prop Ints(string n, params int[] v) { return new Prop { Name = n, Type = "ArrayProperty", Raw = BitConverter.GetBytes(v.Length).Concat(v.SelectMany(BitConverter.GetBytes)).ToArray() }; }
        static List<Prop> L(params Prop[] p) { return p.ToList(); }

        static Prop Binds(string name, string pairs)
        {
            return new Prop { Name = name, Type = "ArrayProperty", Items = pairs.Split(' ').Select(x => x.Split('=')).Select(x => L(
                N("Action", x[0]), N("Key", x[1]), E("AxisSign", "EAxisSign", "AxisSign_None"), E("PressType", "EButtonPressType", "BPT_Normal"),
                F("Speed", 0), B("bRequired", false), E("Remappable", "ERemappable", "Remappable_All"))).ToList() };
        }

        static SaveFile Fake(int tick, float fov, float sens, string pad, string device, bool second = false)
        {
            var s = new SaveFile { Engine = 868, Licensee = 32, TypeVersion = 0 };
            s.Root = Prop.BuildObject(L(I("SaveTick", tick), S("Account", "private é 日本"), Ints("Profiles", 0)));
            Action<string, List<Prop>> add = (t, p) => s.Objects.Add(new SaveObject { Type = t, Index = (uint)s.Objects.Count, Data = Prop.BuildObject(p) });
            add("TAGame.Profile_TA", L(Ints("SaveObjects", 1, 2, 3, 4)));
            add(Settings.Camera, L(T("Camera", "ProfileCameraSettings", F("FOV", fov), F("Height", 110), F("Pitch", -4), F("Stiffness", 0.45f), F("SwivelSpeed", 4.7f), F("TransitionSpeed", 1.2f)),
                B("bEnableCameraShake", false), T("CameraKBM", "ProfileCameraInputSettings", F("FreeLookSpeed", 3)), I("Version", 2)));
            add(Settings.Gamepad, L(Binds("GamepadBindings", pad), F("SteeringSensitivity", sens), F("AirControlSensitivity", sens + 0.1f), F("ControllerDeadzone", 0.05f)));
            add(Settings.Controls, L(E("ForceFeedbackMode", "EForceFeedbackMode", "ForceFeedbackMode_Disabled")));
            add(Settings.Keyboard, L(Binds("PCBindings", "ThrottleForward=Z ThrottleReverse=S SteerLeft=Q SteerRight=D Jump=SpaceBar Boost=LeftMouseButton Handbrake=LeftShift PitchUp=Z PitchDown=S YawLeft=Q YawRight=D ToggleRoll=LeftShift SecondaryCamera=RightMouseButton RearCamera=MiddleMouseButton ToggleScoreboard=Tab Chat=T TeamChat=Y"), F("MouseSensitivity", 12)));
            add("TAGame.SoundSettingsSave_TA", L(F("MasterVolume", 0.6f), S("OutputDevice", device)));
            add("TAGame.VideoSettingsSavePC_TA", L(I("MaxFPS", 240)));
            add("TAGame.ProductSave_TA", L(Ints("Garage", Enumerable.Range(0, 5000).ToArray()), S("Secret", "inventory " + device)));
            if (second)
            {
                add("TAGame.Profile_TA", L(I("LocalId", 1), Ints("SaveObjects", 9, 10)));
                add(Settings.Camera, L(T("Camera", "ProfileCameraSettings", F("FOV", 77))));
                add(Settings.Gamepad, L(F("SteeringSensitivity", 1.77f)));
            }
            return s;
        }

        const string PadA = "Jump=XboxTypeS_A Boost=XboxTypeS_B Handbrake=XboxTypeS_LeftShoulder ToggleRoll=XboxTypeS_LeftShoulder RollLeft=XboxTypeS_X SecondaryCamera=XboxTypeS_Y RollRight=XboxTypeS_RightShoulder";
        const string PadB = "Boost=XboxTypeS_RightShoulder RollLeft=XboxTypeS_LeftShoulder";

        static string MakeGame(string name, float fov, float sens, string pad, string device, bool epic = true, bool second = false)
        {
            string root = Path.Combine(work, name), dir = Path.Combine(root, epic ? "SaveDataEpic" : "SaveData", "DBE_Production");
            Directory.CreateDirectory(dir);
            string id = Guid.NewGuid().ToString("N");
            for (int i = 0; i < 2; i++)
            {
                string f = Path.Combine(dir, id + (i == 0 ? "" : "_1") + ".save");
                File.WriteAllBytes(f, Fake(100 - i, fov, sens, pad, device, second).Build());
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-10 - i));
            }
            return root;
        }

        static Account Acc(string root) { return GameFiles.Accounts(new[] { root }).Single(); }
        static Settings Cur(Account a) { return Settings.Read(GameFiles.Load(a).Last().Save); }
        static float Fov(Settings s) { return s.Objects[Settings.Camera].First(p => p.Name == "Camera").Kids.First(p => p.Name == "FOV").Float; }

        // ------------------------------------------------------------ tests

        static void Codec()
        {
            Console.WriteLine(".save file");
            byte[] b = Fake(5, 110, 1.4f, PadA, "Headset", true).Build();
            Check(SaveFile.Parse(b).Build().SequenceEqual(b), "read and written back byte for byte");
            Check(SaveFile.Parse(b).Tick == 5, "save counter read");
            var bad = (byte[])b.Clone(); bad[500] ^= 1;
            try { SaveFile.Parse(bad); Check(false, "damaged file rejected"); } catch (InvalidDataException) { Check(true, "damaged file rejected"); }
            Check(Fov(Settings.Read(SaveFile.Parse(b))) == 110, "two local players: the first one is read");
            // Known CRC vector: same parameters as RocketRP, computed bit by bit.
            uint crc = ~0xEFCBF201u;
            foreach (byte x in Encoding.ASCII.GetBytes("123456789")) { crc ^= (uint)x << 24; for (int i = 0; i < 8; i++) crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1; }
            Check(SaveFile.Crc(Encoding.ASCII.GetBytes("123456789")) == ~crc, "table CRC = bitwise CRC");
        }

        static void Sharing()
        {
            Console.WriteLine("Share code");
            var mine = Settings.Read(Fake(1, 110, 1.4f, PadA, "Paul's headset"));
            List<string> omitted;
            string code = ShareCode.Create("Mes réglages é", mine, out omitted), name;
            Console.WriteLine("         length: " + code.Length + " characters");
            Check(code.Length < 2000, "fits in a Discord message");
            Check(omitted.Count == 0 && !Regex.IsMatch(code, @"[_*~|`>]"), "no formatting characters");
            var got = ShareCode.Read("yo here are my settings " + code.Insert(300, "\r\n") + " gg", out name);
            Check(name == "Mes réglages é", "name kept, surrounding text and line breaks ignored");
            foreach (string t in new[] { Settings.Camera, Settings.Gamepad, Settings.Controls, Settings.Keyboard })
                Check(Prop.BuildObject(got.Objects[t]).SequenceEqual(Prop.BuildObject(mine.Objects[t])), "identical after sharing: " + t);
            Check(!got.Objects.ContainsKey("TAGame.VideoSettingsSavePC_TA"), "video never shared");
            Check(got.Objects["TAGame.SoundSettingsSave_TA"].All(p => p.Name != "OutputDevice"), "audio device name never shared");

            Check(Fails(() => ShareCode.Read(code.Substring(0, code.Length - 40), out name)) != null, "truncated code rejected");
            Check(Fails(() => ShareCode.Read(code.Replace(code.Substring(200, 6), "AAAAAA"), out name)) != null, "altered code rejected");
            Check(Fails(() => ShareCode.Read("hello", out name)) != null, "random text rejected");
            mine.Objects[Settings.Camera].First(p => p.Name == "Camera").Kids[0] = F("FOV", 170);
            Check(Fails(() => ShareCode.Create("x", mine, out omitted)) != null, "impossible field of view rejected");
            mine.Objects[Settings.Camera].First(p => p.Name == "Camera").Kids[0] = F("FOV", float.NaN);
            Check(Fails(() => ShareCode.Create("x", mine, out omitted)) != null, "non-numeric value rejected");

            var rnd = new Random(1);
            int wrong = 0;
            byte[] raw = Convert.FromBase64String(code.Substring(5, (code.Length - 6) / 4 * 4));
            for (int i = 0; i < 3000; i++)
            {
                var r = (byte[])raw.Clone();
                for (int k = 0; k < 3; k++) r[rnd.Next(r.Length)] = (byte)rnd.Next(256);
                try { ShareCode.Read("RLP1." + Convert.ToBase64String(r) + ".", out name); } catch (UserError) { } catch (Exception) { wrong++; }
            }
            Check(wrong == 0, "3000 tampered codes: no crash");
        }

        static void Applying()
        {
            Console.WriteLine("Applying");
            string rootA = MakeGame("A", 110, 1.4f, PadA, "Headset A"), rootB = MakeGame("B", 95, 2.2f, PadB, "Speakers B", false, true);
            Account a = Acc(rootA), b = Acc(rootB);
            Check(a.Epic && !b.Epic, "Epic and Steam accounts found");
            string backups = Path.Combine(work, "backups"), name;
            Directory.CreateDirectory(backups);
            List<string> omitted;
            var original = b.Files().ToDictionary(f => f, File.ReadAllBytes);
            var got = ShareCode.Read(ShareCode.Create("A", Cur(a), out omitted), out name);
            Check(!got.IsActiveIn(Cur(b), true), "before: not in use");
            var before = GameFiles.Load(b).Last().Save;
            var old = Cur(b);
            GameFiles.Apply(b, got, true, backups);
            Check(got.IsActiveIn(Cur(b), true) && Fov(Cur(b)) == 110, "after: in use for the other player");
            var loaded = GameFiles.Load(b);
            Check(loaded.Count == 2 && loaded.All(l => Fov(Settings.Read(l.Save)) == 110), "every copy of the save is up to date");
            var after = loaded.Last().Save;
            var managed = new List<SaveObject>(Settings.AllClasses.Select(before.Find));
            Check(before.Root.SequenceEqual(after.Root) && Enumerable.Range(0, before.Objects.Count).All(i =>
                (managed.Contains(before.Objects[i]) && before.Objects[i].Type != "TAGame.VideoSettingsSavePC_TA") || before.Objects[i].Data.SequenceEqual(after.Objects[i].Data)), "inventory, video, 2nd player and the rest: untouched");
            Check(Cur(b).Objects["TAGame.SoundSettingsSave_TA"].Any(p => p.Name == "OutputDevice" && p.Text == "Speakers B"), "receiver's audio device kept");
            Check(Directory.GetDirectories(backups).Length == 1 && original.All(o => File.ReadAllBytes(Path.Combine(Directory.GetDirectories(backups)[0], Path.GetFileName(o.Key))).SequenceEqual(o.Value)), "faithful backup");
            GameFiles.Apply(b, old, false, backups);
            Check(original.All(o => File.ReadAllBytes(o.Key).SequenceEqual(o.Value)), "undo: files identical to the original");

            GameFiles.Apply(b, got.Only(new[] { "camera" }), true, backups);
            Check(Fov(Cur(b)) == 110 && Cur(b).Bindings(Settings.Gamepad, "GamepadBindings").Count == 2, "a single category: the rest stays put");
            GameFiles.Apply(b, old, false, backups);

            Game.Look = () => Presence.Window;
            Check(Fails(() => GameFiles.Apply(b, got, true, backups)) != null && original.All(o => File.ReadAllBytes(o.Key).SequenceEqual(o.Value)), "game open: refused, nothing written");
            int calls = 0;
            Game.Look = () => ++calls > 2 ? Presence.Process : Presence.None; // opens between the two files
            Check(Fails(() => GameFiles.Apply(b, got, true, backups)) != null && original.All(o => File.ReadAllBytes(o.Key).SequenceEqual(o.Value)), "failure halfway: everything is put back");
            Game.Look = () => Presence.None;
            string newest = b.Files().OrderByDescending(File.GetLastWriteTimeUtc).First();
            using (new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(Fails(() => GameFiles.Apply(b, got, true, backups)) != null, "save locked for good: clean refusal");
            Check(original.All(o => File.ReadAllBytes(o.Key).SequenceEqual(o.Value)) && Directory.GetFiles(b.Folder).Length == 2, "save locked for good: nothing changed, no file left behind");

            // Like OneDrive while it uploads (error 1175 there, 32 here): the file can be written to, but not replaced.
            using (new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int code = 0;
                File.WriteAllBytes(newest + ".x", new byte[1]);
                try { File.Replace(newest + ".x", newest, null); } catch (IOException e) { code = e.HResult & 0xFFFF; }
                File.Delete(newest + ".x");
                Check(code != 0, "save held by another app: replacing it is refused (error " + code + ")");
                Check(Fails(() => GameFiles.Apply(b, got, true, backups)) == null && got.IsActiveIn(Cur(b), true), "save held by OneDrive: applied anyway");
            }
            GameFiles.Apply(b, old, false, backups);
            Check(original.All(o => File.ReadAllBytes(o.Key).SequenceEqual(o.Value)) && Directory.GetFiles(b.Folder).Length == 2, "save held by OneDrive: undone, no file left behind");
            var held = new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.Read);
            new Thread(() => { Thread.Sleep(600); held.Dispose(); }).Start();
            Check(Fails(() => GameFiles.Apply(b, got, true, backups)) == null && got.IsActiveIn(Cur(b), true), "save locked for a moment: waits, then applies");
            GameFiles.Apply(b, old, false, backups);

            byte[] other = Fake(200, 88, 1, PadA, "x").Build();
            string first = GameFiles.Load(b).First().Path;
            calls = 0;
            Game.Look = () => { if (++calls == 2) File.WriteAllBytes(first, other); return Presence.None; };
            Check(Fails(() => GameFiles.Apply(b, got, true, backups)) != null && File.ReadAllBytes(first).SequenceEqual(other), "save changed by someone else meanwhile: refused, their version kept");
            Game.Look = () => Presence.None;
            File.WriteAllBytes(first, original[first]);

            File.WriteAllBytes(newest, new byte[100]);
            Check(Fails(() => GameFiles.Apply(b, got, true, backups)) != null, "unreadable recent save: refused");
        }

        // ------------------------------------------------------------ interface

        static void Pump(int ms = 60)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }

        static void Shot(Window w, string name)
        {
            Pump(150);
            var root = (FrameworkElement)w.Content;
            var bmp = new RenderTargetBitmap((int)(root.ActualWidth * 1.5), (int)(root.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(w.Background, null, new Rect(root.RenderSize));
            bmp.Render(back);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(Path.Combine(work, name))) png.Save(f);
        }

        static IEnumerable<T> All<T>(DependencyObject o) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is T) yield return (T)c;
                foreach (var x in All<T>(c)) yield return x;
            }
        }

        static void Press(Button b) { ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)).Invoke(); Pump(); }
        static void Dialog(Window w, string text) { Press(((StackPanel)w.FindName("DialogButtons")).Children.Cast<Button>().Single(b => (string)b.Content == text)); }
        static string Toast(Window w) { return ((Border)w.FindName("Toast")).Visibility == Visibility.Visible ? ((TextBlock)w.FindName("ToastText")).Text : ""; }
        static List<Card> Cards(Window w) { return ((ItemsControl)w.FindName("Profiles")).Items.Cast<Card>().ToList(); }
        static void CardButton(Window w, string profile, string tag) { Press(All<Button>((ItemsControl)w.FindName("Profiles")).First(b => (string)b.Tag == tag && ((Card)b.DataContext).Name == profile)); }

        static string clip = "", rootA, rootB;
        static int launched;
        static Window a, b;

        /// <summary>Two players, each with their own game and their own app.</summary>
        static void Open(string title)
        {
            Console.WriteLine(title);
            MainWindow.ReadClipboard = () => clip;
            MainWindow.WriteClipboard = t => clip = t;
            Game.Launch = x => launched++;
            rootA = MakeGame("uiA", 110, 1.4f, PadA, "a"); rootB = MakeGame("uiB", 95, 2.2f, PadB, "b");
            a = new MainWindow(new[] { rootA }, Path.Combine(work, "dataA")).Window;
            b = new MainWindow(new[] { rootB }, Path.Combine(work, "dataB")).Window;
            foreach (var w in new[] { a, b }) { w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -8000; w.ShowInTaskbar = false; w.ShowActivated = false; w.Show(); }
        }

        /// <summary>B uses A's settings; returns the name of the profile holding B's old ones.</summary>
        static string Give()
        {
            Press((Button)a.FindName("CopyButton"));
            Press((Button)b.FindName("PasteButton"));
            All<TextBox>((DependencyObject)b.FindName("DialogBody")).First().Text = "Paul's settings";
            Dialog(b, "Use in game");
            return Cards(b).Single(c => !c.Active).Name;
        }

        static void Interface()
        {
            Open("Interface");
            Shot(b, "1-empty.png");

            Press((Button)a.FindName("CopyButton"));
            Check(clip.StartsWith("RLP1.") && Toast(a).StartsWith("Settings copied"), "copy my settings");
            Press((Button)b.FindName("PasteButton"));
            Shot(b, "2-paste.png");
            var name = All<TextBox>((DependencyObject)b.FindName("DialogBody")).First();
            name.Text = "Paul's settings";
            Dialog(b, "Use in game");
            Check(Fov(Cur(Acc(rootB))) == 110 && Cards(b).Count == 2 && Cards(b).Single(c => c.Active).Name == "Paul's settings", "paste then use in game, old settings kept in a profile");
            Shot(b, "3-profiles.png");
            string old = Cards(b).Single(c => !c.Active).Name;
            CardButton(b, old, "use");
            Check(Fov(Cur(Acc(rootB))) == 95 && Cards(b).Count == 2, "one click on the old profile puts it back");
            Press(((StackPanel)b.FindName("ToastButtons")).Children.Cast<Button>().Single());
            Check(Fov(Cur(Acc(rootB))) == 110, "undo");
            CardButton(b, old, "view");
            Shot(b, "4-details.png");
            Dialog(b, "Close");

            clip = "nothing useful";
            Press((Button)b.FindName("PasteButton"));
            Check(((TextBlock)b.FindName("DialogTitle")).Text == "Paste settings", "clipboard without a code: box to paste by hand");
            Dialog(b, "Cancel");
            clip = "RLP1.AAAAAAAAAAAAAAAAAAAA.";
            Press((Button)b.FindName("PasteButton"));
            Check(((TextBlock)b.FindName("DialogTitle")).Text == "That didn't work", "damaged code: clear message");
            Dialog(b, "OK");
            Check(new ProfileStore(Path.Combine(work, "dataB")).All().Count == 2, "profiles found again after restarting the app");
            b.Width = b.MinWidth; b.Height = b.MinHeight;
            Shot(b, "8-small.png");
            a.Close(); b.Close();

            var none = new MainWindow(new[] { Path.Combine(work, "missing") }, Path.Combine(work, "dataC")).Window;
            Check(!((Button)none.FindName("CopyButton")).IsEnabled, "without the game: buttons disabled, no crash");
        }

        static void Waiting()
        {
            Open("Waiting for the game");
            string old = Give();
            Game.Look = () => Presence.Window;
            Pump(1200);
            CardButton(b, old, "use");
            Shot(b, "5-game-open.png");
            Dialog(b, "When I close the game");
            Pump(1300);
            Check(Fov(Cur(Acc(rootB))) == 110 && Toast(b).Contains("as soon as"), "game open: waiting");
            Game.Look = () => Presence.None;
            Pump(1300);
            Check(Fov(Cur(Acc(rootB))) == 95, "game closed: applied by itself, in about a second");
            Game.Look = () => Presence.Window;
            Pump(1200);
            CardButton(b, "Paul's settings", "use");
            Dialog(b, "Restart the game"); // no real process to close here
            Game.Look = () => Presence.None;
            Pump(1300);
            Check(Fov(Cur(Acc(rootB))) == 110 && launched == 1, "restart: applied, then game launched once");

            Func<string> state = () => ((TextBlock)b.FindName("GameState")).Text;
            Game.Look = () => Presence.Process;
            Pump(700);
            Check(state() == "Game open", "game starting, no window yet: not mistaken for closing");
            Game.Look = () => Presence.Window;
            Pump(700);
            Game.Look = () => Presence.Process;
            Pump(700);
            Check(state() == "Game closing…", "window gone: shown as closing right away");
            CardButton(b, old, "use");
            Check(((Grid)b.FindName("Overlay")).Visibility != Visibility.Visible && Toast(b).Contains("still closing") && Fov(Cur(Acc(rootB))) == 110, "game closing: waits without asking");
            Shot(b, "6-closing.png");
            Game.Look = () => Presence.None;
            Pump(1300);
            Check(state() == "Game closed" && Fov(Cur(Acc(rootB))) == 95, "then applied once the game is gone");

        }

        static void Exporting()
        {
            Open("Export and import");
            string old = Give();
            string file = Path.Combine(work, "export.txt"), proposed = null;
            MainWindow.AskExportPath = (w, n) => { proposed = n; return null; };
            CardButton(b, old, "export");
            Check(!File.Exists(file) && proposed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0, "export cancelled: nothing written, valid file name offered (" + proposed + ")");
            MainWindow.AskExportPath = (w, n) => file;
            CardButton(b, "Paul's settings", "export");
            Check(File.Exists(file) && Toast(b).Contains("exported"), "export a profile to a file");
            Shot(b, "7-exported.png");
            MainWindow.AskImportPath = w => file;
            Press((Button)a.FindName("ImportButton"));
            Dialog(a, "Save only");
            Check(Cards(a).Single().Name == "Paul's settings" && Cards(a).Single().Active, "import the file on another PC: same name, same settings");
            Press((Button)a.FindName("ExportButton"));
            string exported;
            Check(Fov(ShareCode.Read(File.ReadAllText(file), out exported)) == 110 && Toast(a).Contains("video settings"), "export my current settings, says that video is left out");
            File.WriteAllText(file, "shopping list");
            Press((Button)a.FindName("ImportButton"));
            Check(((TextBlock)a.FindName("DialogTitle")).Text == "That didn't work", "import an unrelated file: clear message");
            Dialog(a, "OK");
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            // tests.exe <folder> <part>: the parts are independent, test.sh runs them at the same time.
            var parts = new Dictionary<string, Action> { { "codec", Codec }, { "sharing", Sharing }, { "files", Applying }, { "interface", Interface }, { "waiting", Waiting }, { "export", Exporting } };
            work = Path.Combine(Path.GetFullPath(args[0]), "run-" + args[1]);
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            Game.Look = () => Presence.None;
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { parts[args[1]](); } catch (Exception e) { Check(false, "exception : " + e); }
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }
    }
}
