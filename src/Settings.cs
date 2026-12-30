using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RLProfils
{
    public sealed class Category
    {
        public string Id, Label;
        public string[] Classes;
        public bool Shareable = true, Default = true;
    }

    /// <summary>A set of settings: the properties of each of the game's object classes.</summary>
    public sealed class Settings
    {
        public const string Camera = "TAGame.ProfileCameraSave_TA";
        public const string Gamepad = "TAGame.ProfileGamepadSave_TA";
        public const string Controls = "TAGame.ProfileControlsSave_TA";
        public const string Keyboard = "TAGame.ProfilePCSave_TA";

        public static readonly Category[] Categories = {
            new Category { Id = "camera", Label = "Camera", Classes = new[] { Camera } },
            new Category { Id = "controller", Label = "Controller", Classes = new[] { Gamepad, Controls } },
            new Category { Id = "keyboard", Label = "Keyboard & mouse", Classes = new[] { Keyboard } },
            new Category { Id = "gameplay", Label = "Gameplay", Classes = new[] { "TAGame.GameplaySettingsSave_TA", "TAGame.ProfileGameplaySave_TA" } },
            new Category { Id = "chat", Label = "Quick chat", Classes = new[] { "TAGame.ProfileQuickChatSave_TA" } },
            new Category { Id = "sound", Label = "Sound", Classes = new[] { "TAGame.SoundSettingsSave_TA" } },
            // Depends on the screen and the PC: never sent, and opt-in for your own profiles.
            new Category { Id = "video", Label = "Video", Classes = new[] { "TAGame.VideoSettingsSavePC_TA" }, Shareable = false, Default = false },
        };

        public static readonly string[] AllClasses = Categories.SelectMany(c => c.Classes).ToArray();

        public Dictionary<string, List<Prop>> Objects = new Dictionary<string, List<Prop>>();

        public bool Has(Category c) { return c.Classes.Any(Objects.ContainsKey); }

        public Settings Only(IEnumerable<string> categoryIds)
        {
            var keep = Categories.Where(c => categoryIds.Contains(c.Id)).SelectMany(c => c.Classes).ToList();
            return new Settings { Objects = Objects.Where(o => keep.Contains(o.Key)).ToDictionary(o => o.Key, o => o.Value) };
        }

        public static Settings Read(SaveFile save)
        {
            var s = new Settings();
            foreach (string type in AllClasses)
            {
                var o = save.Find(type);
                if (o == null) continue;
                var props = Prop.ParseObject(o.Data);
                if (!Prop.BuildObject(props).SequenceEqual(o.Data))
                    throw new UserError("Rocket League changed its settings format. Nothing was modified: the app needs an update.");
                s.Objects[type] = props;
            }
            if (!s.Objects.ContainsKey(Camera) && !s.Objects.ContainsKey(Gamepad))
                throw new UserError("No settings found in this account's save.");
            return s;
        }

        /// <summary>A reference to another object only makes sense in the save it came from.</summary>
        static bool HasReference(Prop p)
        {
            return p.Type == "ObjectProperty"
                || (p.Kids != null && p.Kids.Any(HasReference))
                || (p.Items != null && p.Items.Any(i => i.Any(HasReference)));
        }

        /// <summary>
        /// The result of applying <paramref name="source"/> to <paramref name="target"/>. A missing value
        /// means "default", so the whole object is replaced, except for what doesn't travel.
        /// </summary>
        public static List<Prop> Merge(List<Prop> source, List<Prop> target, bool shared)
        {
            Func<Prop, bool> travels = p => !HasReference(p) && (!shared || ShareCode.IsPortable(p));
            var result = source.Where(travels).ToList();
            int at = 0;
            foreach (var p in target)
            {
                int same = result.FindIndex(q => q.Name == p.Name && q.Index == p.Index);
                if (same >= 0) at = same + 1;
                else if (!travels(p)) result.Insert(at++, p);
            }
            return result;
        }

        public bool IsActiveIn(Settings current, bool shared)
        {
            var common = Objects.Where(o => current.Objects.ContainsKey(o.Key)).ToList();
            return common.Count > 0 && common.All(o => Prop.Canonical(Merge(o.Value, current.Objects[o.Key], shared))
                .SequenceEqual(Prop.Canonical(current.Objects[o.Key])));
        }

        // ------------------------------------------------------------ display

        static readonly string[][] Fields = {
            new[] { Camera, "Camera.FOV", "Field of view", "0" },
            new[] { Camera, "Camera.Distance", "Distance", "0" },
            new[] { Camera, "Camera.Height", "Height", "0" },
            new[] { Camera, "Camera.Pitch", "Angle", "0.#" },
            new[] { Camera, "Camera.Stiffness", "Stiffness", "0.00" },
            new[] { Camera, "Camera.SwivelSpeed", "Swivel speed", "0.0" },
            new[] { Camera, "Camera.TransitionSpeed", "Transition speed", "0.0" },
            new[] { Gamepad, "SteeringSensitivity", "Steering sensitivity", "0.00" },
            new[] { Gamepad, "AirControlSensitivity", "Aerial sensitivity", "0.00" },
            new[] { Gamepad, "ControllerDeadzone", "Controller deadzone", "0.00" },
            new[] { Gamepad, "DodgeInputThreshold", "Dodge deadzone", "0.00" },
            new[] { Keyboard, "MouseSensitivity", "Mouse sensitivity", "0.0" },
        };

        static readonly Dictionary<string, string> Actions = new Dictionary<string, string> {
            { "ThrottleForward", "Drive forward" }, { "ThrottleReverse", "Drive backwards" }, { "SteerLeft", "Steer left" }, { "SteerRight", "Steer right" },
            { "Jump", "Jump" }, { "JumpAlternative", "Jump (2nd key)" }, { "Boost", "Boost" }, { "Handbrake", "Powerslide" },
            { "ToggleRoll", "Air roll" }, { "RollLeft", "Air roll left" }, { "RollRight", "Air roll right" },
            { "PitchUp", "Pitch up" }, { "PitchDown", "Pitch down" }, { "YawLeft", "Yaw left" }, { "YawRight", "Yaw right" },
            { "SecondaryCamera", "Ball cam" }, { "RearCamera", "Rear view" }, { "UsePickup", "Use item" }, { "NextPickup", "Next item" },
            { "ToggleScoreboard", "Scoreboard" }, { "PushToTalk", "Push to talk" }, { "Chat", "Chat" }, { "TeamChat", "Team chat" }, { "PartyChat", "Party chat" },
            { "ChatPreset1", "Quick chat 1" }, { "ChatPreset2", "Quick chat 2" }, { "ChatPreset3", "Quick chat 3" }, { "ChatPreset4", "Quick chat 4" },
            { "ResetTraining", "Reset training" }, { "FastFreeplay", "Quick free play" }, { "AutoSaveReplay", "Save replay" },
        };

        static readonly Dictionary<string, string> Keys = new Dictionary<string, string> {
            { "None", "none" }, { "XboxTypeS_A", "A / Cross" }, { "XboxTypeS_B", "B / Circle" }, { "XboxTypeS_X", "X / Square" }, { "XboxTypeS_Y", "Y / Triangle" },
            { "XboxTypeS_LeftShoulder", "LB / L1" }, { "XboxTypeS_RightShoulder", "RB / R1" }, { "XboxTypeS_LeftTrigger", "LT / L2" }, { "XboxTypeS_RightTrigger", "RT / R2" },
            { "XboxTypeS_LeftTriggerAxis", "LT / L2" }, { "XboxTypeS_RightTriggerAxis", "RT / R2" },
            { "XboxTypeS_LeftThumbstick", "Left stick click" }, { "XboxTypeS_RightThumbstick", "Right stick click" },
            { "XboxTypeS_LeftX", "Left stick ↔" }, { "XboxTypeS_LeftY", "Left stick ↕" }, { "XboxTypeS_RightX", "Right stick ↔" }, { "XboxTypeS_RightY", "Right stick ↕" },
            { "XboxTypeS_DPad_Up", "D-pad ↑" }, { "XboxTypeS_DPad_Down", "D-pad ↓" }, { "XboxTypeS_DPad_Left", "D-pad ←" }, { "XboxTypeS_DPad_Right", "D-pad →" },
            { "XboxTypeS_Back", "Select / Share" }, { "XboxTypeS_Start", "Start / Options" },
            { "LeftMouseButton", "Left click" }, { "RightMouseButton", "Right click" }, { "MiddleMouseButton", "Middle click" }, { "SpaceBar", "Space" },
        };

        string Value(string[] field)
        {
            List<Prop> list;
            if (!Objects.TryGetValue(field[0], out list)) return null;
            Prop p = null;
            foreach (string part in field[1].Split('.'))
            {
                p = list == null ? null : list.FirstOrDefault(x => x.Name == part);
                if (p == null) return "default";
                list = p.Kids;
            }
            return p.Type == "FloatProperty" ? p.Float.ToString(field[3], CultureInfo.InvariantCulture) : "?";
        }

        public List<KeyValuePair<string, string>> Bindings(string type, string array)
        {
            var result = new List<KeyValuePair<string, string>>();
            List<Prop> list;
            if (!Objects.TryGetValue(type, out list)) return result;
            var p = list.FirstOrDefault(x => x.Name == array);
            if (p == null || p.Items == null) return result;
            foreach (var item in p.Items)
            {
                var action = item.FirstOrDefault(x => x.Name == "Action" && x.Type == "NameProperty");
                var key = item.FirstOrDefault(x => x.Name == "Key" && x.Type == "NameProperty");
                if (action == null) continue;
                string a = action.Text, k = key == null ? "None" : key.Text;
                result.Add(new KeyValuePair<string, string>(Actions.ContainsKey(a) ? Actions[a] : a, Keys.ContainsKey(k) ? Keys[k] : k));
            }
            return result;
        }

        public string Summary()
        {
            var parts = new List<string>();
            foreach (var f in new[] { new[] { "Camera.FOV", "FOV" }, new[] { "Camera.Distance", "Dist." }, new[] { "Camera.Height", "Height" }, new[] { "Camera.Pitch", "Angle" }, new[] { "Camera.Stiffness", "Stiffness" } })
            {
                string v = Value(Fields.First(x => x[1] == f[0]));
                if (v != null && v != "default") parts.Add(f[1] + " " + v);
            }
            string s = Value(Fields.First(x => x[1] == "SteeringSensitivity")), a = Value(Fields.First(x => x[1] == "AirControlSensitivity"));
            if (s != null && (s != "default" || a != "default")) parts.Add("Sens. " + (s == "default" ? "def." : s) + " / " + (a == "default" ? "def." : a));
            return parts.Count > 0 ? string.Join("   ", parts) : string.Join(", ", Categories.Where(Has).Select(c => c.Label));
        }

        /// <summary>Rows: (title, null) for a section, (label, value) otherwise.</summary>
        public List<KeyValuePair<string, string>> Details()
        {
            var rows = new List<KeyValuePair<string, string>>();
            foreach (var c in Categories.Where(Has))
            {
                int before = rows.Count;
                rows.Add(new KeyValuePair<string, string>(c.Label, null));
                foreach (var f in Fields.Where(f => c.Classes.Contains(f[0])))
                {
                    string v = Value(f);
                    if (v != null) rows.Add(new KeyValuePair<string, string>(f[2], v));
                }
                if (c.Id == "controller") rows.AddRange(Bindings(Gamepad, "GamepadBindings"));
                if (c.Id == "keyboard") rows.AddRange(Bindings(Keyboard, "PCBindings"));
                if (rows.Count == before + 1) rows.Add(new KeyValuePair<string, string>("Included in this profile", ""));
            }
            return rows;
        }
    }
}
