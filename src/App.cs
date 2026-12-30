using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("RL Profiles")]
[assembly: AssemblyProduct("RL Profiles")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace RLProfils
{
    /// <summary>What the list shows for a profile.</summary>
    public sealed class Card
    {
        public Profile Profile { get; set; }
        public string Name { get; set; }
        public string Summary { get; set; }
        public string Content { get; set; }
        public bool Active { get; set; }
    }

    public sealed class MainWindow
    {
        sealed class Pending { public Settings Settings; public bool Shared, Relaunch; public string Name, Text; public DateTime? CloseAsked; }

        public readonly Window Window;
        readonly ProfileStore store;
        readonly string[] roots;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        readonly DispatcherTimer toastTimer = new DispatcherTimer();

        List<Account> accounts = new List<Account>();
        List<Profile> profiles = new List<Profile>();
        Account account;
        Settings current;
        DateTime currentStamp;
        bool running, hadWindow, closing; // closing: the game's window is gone but it is still writing its save
        Pending pending;

        public static Func<string> ReadClipboard = () => Clipboard.ContainsText() ? Clipboard.GetText() : "";
        public static Action<string> WriteClipboard = text => Clipboard.SetDataObject(text, true);
        /// <summary>Where to export to / import from; null if the user cancels.</summary>
        public static Func<Window, string, string> AskExportPath = (owner, name) =>
        {
            var d = new SaveFileDialog { Title = "Export profile", FileName = name, DefaultExt = ".txt", Filter = "RL Profiles export (*.txt)|*.txt" };
            return d.ShowDialog(owner) == true ? d.FileName : null;
        };
        public static Func<Window, string> AskImportPath = owner =>
        {
            var d = new OpenFileDialog { Title = "Import profile", Filter = "RL Profiles export (*.txt)|*.txt|All files (*.*)|*.*" };
            return d.ShowDialog(owner) == true ? d.FileName : null;
        };

        public MainWindow(string[] roots, string data)
        {
            this.roots = roots;
            store = new ProfileStore(data);
            using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml")) Window = (Window)XamlReader.Load(xaml);
            using (var logo = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
                Get<Image>("Logo").Source = BitmapFrame.Create(logo, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            Get<Button>("CopyButton").Click += delegate { Guard(() => Copy(CurrentName("Shared settings"), Need())); };
            Get<Button>("ExportButton").Click += delegate { Guard(() => Export(CurrentName("My settings"), Need())); };
            Get<Button>("ImportButton").Click += delegate { Guard(Import); };
            Get<Button>("PasteButton").Click += delegate { Guard(() => Paste(ReadClipboard())); };
            Get<Button>("NewButton").Click += delegate { Guard(() => SaveDialog("Save my current settings", Need(), "", false)); };
            Get<Button>("LaunchGame").Click += delegate { Guard(() => Game.Launch(account)); };
            Get<Button>("AccountButton").Click += delegate { AccountMenu(); };
            Get<ItemsControl>("Profiles").AddHandler(Button.ClickEvent, new RoutedEventHandler(CardClick));
            Window.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && Get<Grid>("Overlay").Visibility == Visibility.Visible) { CloseDialog(); e.Handled = true; }
                else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !(Keyboard.FocusedElement is TextBox) && Get<Grid>("Overlay").Visibility != Visibility.Visible)
                { Guard(() => Paste(ReadClipboard())); e.Handled = true; }
            };
            Window.Closing += (s, e) =>
            {
                if (pending != null && MessageBox.Show(Window, "“" + pending.Name + "” is waiting for the game to close. If you quit now, it won't be applied.\n\nQuit anyway?",
                    "RL Profiles", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) e.Cancel = true;
            };
            Window.SourceInitialized += delegate
            {
                int on = 1, color = 0x210C03; // dark title bar, then its exact color (0xBBGGRR, Windows 11 only)
                var handle = new WindowInteropHelper(Window).Handle;
                try { DwmSetWindowAttribute(handle, 20, ref on, 4); DwmSetWindowAttribute(handle, 35, ref color, 4); } catch (Exception) { }
            };
            toastTimer.Tick += delegate { HideToast(); };
            timer.Tick += delegate { Tick(); };

            accounts = GameFiles.Accounts(roots);
            account = accounts.FirstOrDefault();
            Look();
            Refresh();
            timer.Start();
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

        void Guard(Action action)
        {
            try { action(); }
            catch (UserError e) { Message("That didn't work", e.Message); }
            catch (Exception e) { Message("Unexpected error", e.Message); }
        }

        Settings Need()
        {
            if (current == null) throw new UserError(accounts.Count == 0
                ? "I can't find Rocket League on this PC. Launch the game once, then reopen the app."
                : "This account's settings can't be read right now.");
            return current;
        }

        // ------------------------------------------------------------ state

        void Look()
        {
            var seen = Game.Look();
            running = seen != Presence.None;
            hadWindow = running && (hadWindow || seen == Presence.Window);
            closing = hadWindow && seen == Presence.Process;
        }

        void Tick()
        {
            bool wasRunning = running, wasClosing = closing;
            Look();
            bool changed = running != wasRunning;
            if (closing != wasClosing) ShowGame();
            // Wait for one more tick after the game is gone before touching its save.
            if (pending != null && !running && !changed) { var p = pending; pending = null; HideToast(); Guard(() => ApplyNow(p.Settings, p.Shared, p.Name, p.Relaunch)); return; }
            if (pending != null && pending.CloseAsked != null && DateTime.Now - pending.CloseAsked > TimeSpan.FromSeconds(90))
            {
                pending.CloseAsked = null;
                ShowPending("Rocket League didn't close. Close it yourself: “" + pending.Name + "” will be applied right after.");
            }
            DateTime stamp = DateTime.MinValue;
            try
            {
                if (account == null) { accounts = GameFiles.Accounts(roots); account = accounts.FirstOrDefault(); }
                if (account != null) stamp = account.LastWrite();
            }
            catch (IOException) { return; }
            if (changed || stamp != currentStamp) Refresh();
        }

        public void Refresh()
        {
            string problem = null;
            try
            {
                currentStamp = account == null ? DateTime.MinValue : account.LastWrite();
                current = account == null ? null : Settings.Read(GameFiles.Load(account).Last().Save);
            }
            catch (UserError e) { current = null; problem = e.Message; }
            catch (Exception e) { if (!running) { current = null; problem = e.Message; } } // the game may be writing

            profiles = store.All();
            var cards = profiles.Select(p => new Card
            {
                Profile = p, Name = p.Name, Summary = p.Settings.Summary(),
                Content = string.Join(", ", Settings.Categories.Where(p.Settings.Has).Select(c => c.Label)) + (p.Shared ? "  ·  imported" : ""),
                Active = current != null && p.Settings.IsActiveIn(current, p.Shared)
            }).ToList();
            Get<ItemsControl>("Profiles").ItemsSource = cards;
            Get<TextBlock>("ProfilesHint").Text = cards.Count > 0 ? "Click a profile to use it in game." : "No profiles yet. Save your settings, or paste a friend's.";

            var active = cards.FirstOrDefault(c => c.Active);
            Get<TextBlock>("CurrentTitle").Text = current == null ? "Settings not found" : active != null ? "In game: " + active.Name : "Your current settings aren't saved in a profile";
            Get<TextBlock>("CurrentSummary").Text = current != null ? current.Summary() : problem ?? "Launch Rocket League once on this PC: the app will find your account by itself.";
            foreach (string b in new[] { "CopyButton", "ExportButton", "NewButton" }) Get<Button>(b).IsEnabled = current != null;
            ShowGame();
            var ab = Get<Button>("AccountButton");
            ab.Visibility = accounts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (account != null) ab.Content = account.ToString() + "  ▾";
        }

        void ShowGame()
        {
            Get<Button>("LaunchGame").Visibility = account != null && !running ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("GameState").Text = closing ? "Game closing…" : running ? "Game open" : "Game closed";
            Get<System.Windows.Shapes.Ellipse>("GameDot").Fill = (Brush)Window.Resources[closing ? "Accent" : running ? "Green" : "Off"];
        }

        void AccountMenu()
        {
            var menu = new ContextMenu { PlacementTarget = Get<Button>("AccountButton"), Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var a in accounts)
            {
                var chosen = a;
                AddItem(menu, a.ToString(), () => { account = chosen; Refresh(); });
            }
            menu.IsOpen = true;
        }

        void AddItem(ContextMenu menu, string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += delegate { Guard(action); };
            menu.Items.Add(item);
        }

        // ------------------------------------------------------------ copy / paste / files

        string CurrentName(string fallback)
        {
            var s = Need();
            var active = profiles.FirstOrDefault(p => p.Settings.IsActiveIn(s, p.Shared));
            return active == null ? fallback : active.Name;
        }

        /// <param name="note">What the code leaves out, as a sentence to show; empty if nothing.</param>
        static string Code(string name, Settings settings, out string note)
        {
            List<string> omitted;
            string code = ShareCode.Create(name, settings, out omitted);
            omitted.InsertRange(0, Settings.Categories.Where(c => !c.Shareable && settings.Has(c)).Select(c => c.Label.ToLowerInvariant() + " settings"));
            note = omitted.Count > 0 ? " Not included: " + string.Join(", ", omitted) + "." : "";
            return code;
        }

        void Copy(string name, Settings settings)
        {
            string note, code = Code(name, settings, out note);
            for (int attempt = 0; ; attempt++)
                try { WriteClipboard(code); break; }
                catch (COMException) { if (attempt == 5) throw new UserError("Another app is using the clipboard. Try again."); Thread.Sleep(60); }
            Notify("Settings copied. Send the code to a friend, they just have to click “Paste settings”."
                + (code.Length > 2000 ? " Discord will turn it into a text file: open it and copy everything." : "") + note, 9);
        }

        /// <summary>A text file holding the share code: it can be imported here, or opened and pasted anywhere.</summary>
        void Export(string name, Settings settings)
        {
            string note, code = Code(name, settings, out note);
            string file = new string(name.Select(c => c == ':' ? '.' : Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            string path = AskExportPath(Window, file + " (Rocket League).txt");
            if (path == null) return;
            string text = string.Join("\r\n",
                "Rocket League settings, exported from RL Profiles on " + DateTime.Now.ToString("d MMM yyyy", CultureInfo.InvariantCulture), "",
                "Profile: " + name, settings.Summary(), "",
                "To use them: open RL Profiles, click \"Import a file\" and pick this file.",
                "You can also copy the code below and click \"Paste settings\".", "", code, "");
            try { File.WriteAllText(path, text, System.Text.Encoding.UTF8); }
            catch (Exception e)
            {
                if (e is IOException || e is UnauthorizedAccessException) throw new UserError("The file can't be written there. Pick another folder.");
                throw;
            }
            Notify("“" + name + "” exported to " + path + "." + note, 9);
        }

        void Import()
        {
            string path = AskImportPath(Window);
            if (path == null) return;
            string text;
            try { text = new FileInfo(path).Length > 1 << 20 ? "" : File.ReadAllText(path); }
            catch (Exception e)
            {
                if (e is IOException || e is UnauthorizedAccessException) throw new UserError("This file can't be read.");
                throw;
            }
            if (!ShareCode.LooksLikeCode(text)) throw new UserError("This file doesn't contain Rocket League settings. Pick a file exported from RL Profiles.");
            PasteFrom(text);
        }

        public void Paste(string text)
        {
            if (ShareCode.LooksLikeCode(text)) PasteFrom(text); else AskCode();
        }

        void AskCode()
        {
            var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var body = new StackPanel();
            body.Children.Add(Paragraph("There is no code in your clipboard. Copy your friend's message, then paste it here."));
            body.Children.Add(box);
            Dialog("Paste settings", body, new[] { Choice("Cancel", null), Choice("Continue", () => PasteFrom(box.Text), true) });
            box.Focus();
        }

        void PasteFrom(string text)
        {
            string name;
            var s = ShareCode.Read(text, out name);
            SaveDialog("Received settings", s, name, true);
        }

        // ------------------------------------------------------------ profiles

        void CardClick(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            var card = button == null ? null : button.DataContext as Card;
            if (card == null) return;
            var p = card.Profile;
            switch ((string)button.Tag)
            {
                case "use": Guard(() => Activate(p.Settings, p.Shared, p.Name)); break;
                case "copy": Guard(() => Copy(p.Name, p.Settings)); break;
                case "export": Guard(() => Export(p.Name, p.Settings)); break;
                case "view": Dialog(p.Name, DetailsView(p.Settings, 420), new[] { Choice("Close", null, true) }); break;
                case "menu":
                    var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                    AddItem(menu, "Rename", () => Rename(p));
                    AddItem(menu, "Replace with my current settings", () => Update(p));
                    AddItem(menu, "Delete", () => Dialog("Delete “" + p.Name + "”?", Paragraph("Your in-game settings won't change."),
                        new[] { Choice("Cancel", null), Choice("Delete", () => { store.Delete(p); Refresh(); }, true) }));
                    menu.IsOpen = true;
                    break;
            }
        }

        void Rename(Profile p)
        {
            var box = new TextBox { Text = p.Name, MaxLength = 40 };
            Dialog("Rename profile", box, new[] { Choice("Cancel", null), Choice("Rename", () => { p.Name = ShareCode.CleanName(box.Text); store.Save(p); Refresh(); }, true) });
            box.Focus();
            box.SelectAll();
        }

        void Update(Profile p)
        {
            var s = Need().Only(Settings.Categories.Where(p.Settings.Has).Select(c => c.Id));
            if (s.Objects.Count == 0) throw new UserError("Your current settings contain none of this profile's categories.");
            p.Settings = s;
            p.Shared = false;
            store.Save(p);
            Refresh();
            Notify("“" + p.Name + "” now contains your current settings.", 5);
        }

        void SaveDialog(string title, Settings settings, string name, bool received)
        {
            var box = new TextBox { Text = name, MaxLength = 40 };
            var checks = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) };
            foreach (var c in Settings.Categories.Where(settings.Has))
                checks.Children.Add(new CheckBox { Content = c.Label, Tag = c.Id, IsChecked = c.Default });
            var body = new DockPanel();
            foreach (UIElement e in new UIElement[] { Label("Profile name"), box, checks }) { DockPanel.SetDock(e, Dock.Top); body.Children.Add(e); }
            body.Children.Add(DetailsView(settings, 270));

            Func<Profile> save = () =>
            {
                var ids = checks.Children.Cast<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
                if (ids.Count == 0) throw new UserError("Tick at least one category.");
                var p = new Profile { Name = ShareCode.CleanName(box.Text), Shared = received, Settings = settings.Only(ids) };
                store.Save(p);
                Refresh();
                return p;
            };
            var buttons = new List<Button> { Choice("Cancel", null) };
            if (received)
            {
                buttons.Add(Choice("Save only", () => { Notify("“" + save().Name + "” is in your profiles.", 5); }));
                buttons.Add(Choice("Use in game", () => { var p = save(); Activate(p.Settings, true, p.Name); }, true));
            }
            else buttons.Add(Choice("Save", () => { Notify("“" + save().Name + "” is in your profiles.", 5); }, true));
            Dialog(title, body, buttons);
            box.Focus();
            box.SelectAll();
        }

        // ------------------------------------------------------------ applying

        public void Activate(Settings settings, bool shared, string name)
        {
            Need();
            if (settings.IsActiveIn(current, shared)) { Notify("“" + name + "” is already in use.", 4); return; }
            Look();
            ShowGame();
            if (!running) { ApplyNow(settings, shared, name, false); return; }
            if (closing)
            {
                pending = new Pending { Settings = settings, Shared = shared, Name = name };
                ShowPending("Rocket League is still closing. “" + name + "” will be applied in a moment.");
                return;
            }

            Dialog("Rocket League is open", Paragraph("The game only reads its settings when it starts, so it has to restart to use “" + name + "”.\n\n" +
                "Don't do this during a match: you would leave it."), new[] {
                Choice("Cancel", null),
                Choice("When I close the game", () => { pending = new Pending { Settings = settings, Shared = shared, Name = name }; ShowPending("“" + name + "” will be applied as soon as you close Rocket League. Keep this app open."); }),
                Choice("Restart the game", () =>
                {
                    bool asked = Game.AskToClose();
                    pending = new Pending { Settings = settings, Shared = shared, Name = name, Relaunch = true };
                    if (asked) pending.CloseAsked = DateTime.Now;
                    ShowPending(asked ? "Closing Rocket League… “" + name + "” comes right after." : "Close Rocket League: “" + name + "” will be applied, then the game restarted.");
                }, true) });
        }

        void ShowPending(string text) { pending.Text = text; Notify(text, 0, "Cancel", () => { pending = null; HideToast(); }); }

        void ApplyNow(Settings settings, bool shared, string name, bool relaunch)
        {
            // Read again before writing: the game may have changed settings since the last refresh.
            Refresh();
            var before = Need();
            var replaced = settings.Objects.Keys.Where(before.Objects.ContainsKey).ToList();
            bool safe = profiles.Any(p => replaced.All(p.Settings.Objects.ContainsKey) && p.Settings.IsActiveIn(before, p.Shared));
            string kept = "";
            Mouse.OverrideCursor = Cursors.Wait; // up to a few seconds if OneDrive is using the save
            try { GameFiles.Apply(account, settings, shared, store.Backups); }
            finally { Mouse.OverrideCursor = null; }
            if (!safe)
            {
                var old = new Profile { Name = "Before " + DateTime.Now.ToString("d MMM HH:mm", CultureInfo.InvariantCulture), Settings = before.Only(Settings.Categories.Where(c => c.Default || settings.Has(c)).Select(c => c.Id)) };
                store.Save(old);
                kept = " Your old settings are kept in “" + old.Name + "”.";
            }
            Refresh();
            var undo = new Settings { Objects = replaced.ToDictionary(k => k, k => before.Objects[k]) };
            if (relaunch) Game.Launch(account);
            Notify("“" + name + "” is set" + (relaunch ? ", the game is restarting." : " for the next time you launch the game.") + kept, relaunch ? 8 : 15,
                relaunch ? null : "Undo", () => { HideToast(); Activate(undo, false, "Your previous settings"); });
        }

        // ------------------------------------------------------------ small interface parts

        void Notify(string text, int seconds, string action = null, Action run = null)
        {
            Get<TextBlock>("ToastText").Text = text;
            var buttons = Get<StackPanel>("ToastButtons");
            buttons.Children.Clear();
            if (action != null)
            {
                var b = new Button { Content = action };
                b.Click += delegate { Guard(run); };
                buttons.Children.Add(b);
            }
            Get<Border>("Toast").Visibility = Visibility.Visible;
            toastTimer.Stop();
            if (seconds > 0) { toastTimer.Interval = TimeSpan.FromSeconds(seconds); toastTimer.Start(); }
        }

        void HideToast()
        {
            toastTimer.Stop();
            if (pending != null) ShowPending(pending.Text); // another message was shown over it
            else Get<Border>("Toast").Visibility = Visibility.Collapsed;
        }

        void Message(string title, string text) { Dialog(title, Paragraph(text), new[] { Choice("OK", null, true) }); }

        Button Choice(string text, Action action, bool primary = false)
        {
            var b = new Button { Content = text, IsDefault = primary, Margin = new Thickness(10, 0, 0, 0) };
            if (primary) b.Style = (Style)Window.Resources["Primary"];
            b.Click += delegate { CloseDialog(); if (action != null) Guard(action); };
            return b;
        }

        void Dialog(string title, UIElement body, IEnumerable<Button> buttons)
        {
            Get<TextBlock>("DialogTitle").Text = title;
            Get<ContentControl>("DialogBody").Content = body;
            var panel = Get<StackPanel>("DialogButtons");
            panel.Children.Clear();
            foreach (var b in buttons) panel.Children.Add(b);
            Get<DockPanel>("Page").IsEnabled = false;
            Get<Grid>("Overlay").Visibility = Visibility.Visible;
            panel.Children[panel.Children.Count - 1].Focus();
        }

        void CloseDialog()
        {
            Get<Grid>("Overlay").Visibility = Visibility.Collapsed;
            Get<DockPanel>("Page").IsEnabled = true;
        }

        Brush Dim { get { return (Brush)Window.Resources["Dim"]; } }

        TextBlock Paragraph(string text) { return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Dim, LineHeight = 21, Margin = new Thickness(0, 0, 0, 12) }; }

        TextBlock Label(string text) { return new TextBlock { Text = text, Foreground = Dim, Margin = new Thickness(0, 0, 0, 6) }; }

        UIElement DetailsView(Settings s, double height)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 12, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foreach (var row in s.Details())
            {
                int n = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                bool title = row.Value == null;
                var left = new TextBlock { Text = row.Key, Foreground = title ? (Brush)Window.Resources["Accent"] : Dim, FontWeight = title ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, title ? 12 : 3, 16, 3), TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetRow(left, n);
                grid.Children.Add(left);
                if (title) continue;
                var right = new TextBlock { Text = row.Value, Margin = new Thickness(0, 3, 0, 3) };
                Grid.SetRow(right, n); Grid.SetColumn(right, 1);
                grid.Children.Add(right);
            }
            return new ScrollViewer { Content = grid, MaxHeight = height, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("en-US"); // .NET messages in English too
            bool first;
            using (new Mutex(true, "RLProfils", out first))
            {
                if (!first) { MessageBox.Show("RL Profiles is already open.", "RL Profiles"); return; }
                var app = new Application();
                app.DispatcherUnhandledException += (s, e) => { MessageBox.Show(e.Exception.Message, "RL Profiles"); e.Handled = true; };
                // --tagame <folder> --data <folder>: work on a copy instead of the real game.
                string tagame = Option(args, "--tagame");
                // The data folder keeps the first version's name so that existing profiles are found.
                string data = Option(args, "--data") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RL Profils");
                app.Run(new MainWindow(tagame == null ? GameFiles.DefaultRoots().ToArray() : new[] { tagame }, data).Window);
            }
        }

        static string Option(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
