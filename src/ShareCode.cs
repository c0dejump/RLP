using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RLProfils
{
    /// <summary>
    /// Settings ↔ text to paste in a chat: "RLP1.&lt;base64&gt;.". The final dot is there to detect a
    /// truncated code. A received code is untrusted: everything is checked before being shown.
    /// </summary>
    public static class ShareCode
    {
        const int MaxPlain = 256 * 1024, MaxText = 128, MaxProps = 5000;
        static readonly Regex Pattern = new Regex(@"RLP1\.([A-Za-z0-9+/\s]{8,60000})\.");
        static readonly Regex NameOk = new Regex(@"^[\x21-\x7E]([\x20-\x7E]{0,126}[\x21-\x7E])?$");

        static readonly string[] Types = { "BoolProperty", "IntProperty", "FloatProperty", "NameProperty", "ByteProperty", "StructProperty", "ArrayProperty" };

        // Limits of the game's menus, so that a code cannot smuggle in an impossible value.
        static readonly Dictionary<string, float[]> Ranges = new Dictionary<string, float[]> {
            { "FOV", new[] { 60f, 110f } }, { "Distance", new[] { 100f, 400f } }, { "Height", new[] { 40f, 200f } }, { "Pitch", new[] { -15f, 0f } },
            { "Stiffness", new[] { 0f, 1f } }, { "SwivelSpeed", new[] { 0f, 10f } }, { "TransitionSpeed", new[] { 0f, 5f } },
            { "SteeringSensitivity", new[] { 0f, 10f } }, { "AirControlSensitivity", new[] { 0f, 10f } },
            { "ControllerDeadzone", new[] { 0f, 1f } }, { "DodgeInputThreshold", new[] { 0f, 1f } }, { "ControllerFreeLookDeadzone", new[] { 0f, 1f } },
        };

        // Frozen dictionary: never reorder, only append (otherwise old codes change meaning).
        static readonly string[] Words = (
            "None Action Key AxisSign EAxisSign AxisSign_None PressType EButtonPressType BPT_Normal Speed bRequired Remappable ERemappable Remappable_All " +
            "GamepadBindings PCBindings Camera ProfileCameraSettings CameraKBM CameraController ProfileCameraInputSettings FOV Height Pitch Distance Stiffness " +
            "SwivelSpeed TransitionSpeed bInvertSwivelPitch bUnconstrainRotation bFreeLookSmoothing CameraAccelRate CameraDecelRate FreeLookSpeed " +
            "bPrefersSecondaryCamera bDisableFreeLookInBallCam bUseBallIndicator bEnableCameraShake bReplayScorerView CameraSettingsPreset PrespawnLerpSpeed " +
            "DemoSelectLerpTime DemoSelectChangeSpawnTime Version SteeringSensitivity AirControlSensitivity ControllerDeadzone ControllerFreeLookDeadzone " +
            "DodgeInputThreshold MouseFreeLookSafety MouseSensitivity KeyboardAxisBlendTime bAirPitchSafetyEnabled ForceFeedbackMode ForceFeedbackMode_Disabled " +
            "ForceFeedbackScale PickupActivationBuffer AxisSign_Positive AxisSign_Negative BPT_Hold BPT_Tap " +
            "ThrottleForward ThrottleReverse SteerLeft SteerRight Jump JumpAlternative Boost Handbrake ToggleRoll RollLeft RollRight PitchUp PitchDown YawLeft YawRight " +
            "SecondaryCamera RearCamera UsePickup NextPickup ToggleScoreboard PushToTalk Chat TeamChat PartyChat ChatPreset1 ChatPreset2 ChatPreset3 ChatPreset4 " +
            "ResetTraining FastFreeplay AutoSaveReplay ToggleMidGameMenu LookUp LookDown LookLeft LookRight SwivelUp SwivelDown SwivelLeft SwivelRight " +
            "FreeLookUp FreeLookDown FreeLookLeft FreeLookRight HoldToFreeLook FreeLookRecenter ReadyUp PostMatchRequeue TargetSelectLeft TargetSelectRight TargetFind " +
            "MusicNextTrack MusicTogglePlaylistSelection Grab ButtonMash ToggleStatGraphs " +
            "XboxTypeS_A XboxTypeS_B XboxTypeS_X XboxTypeS_Y XboxTypeS_LeftShoulder XboxTypeS_RightShoulder XboxTypeS_LeftTrigger XboxTypeS_RightTrigger " +
            "XboxTypeS_LeftTriggerAxis XboxTypeS_RightTriggerAxis XboxTypeS_LeftThumbstick XboxTypeS_RightThumbstick XboxTypeS_LeftX XboxTypeS_LeftY XboxTypeS_RightX XboxTypeS_RightY " +
            "XboxTypeS_DPad_Up XboxTypeS_DPad_Down XboxTypeS_DPad_Left XboxTypeS_DPad_Right XboxTypeS_Back XboxTypeS_Start " +
            "LeftMouseButton RightMouseButton MiddleMouseButton ThumbMouseButton ThumbMouseButton2 MouseScrollUp MouseScrollDown MouseX MouseY " +
            "SpaceBar LeftShift RightShift LeftControl RightControl LeftAlt RightAlt Tab CapsLock Enter Escape BackSpace Up Down Left Right " +
            "A B C D E F G H I J K L M N O P Q R S T U V W X Y Z zero one two three four five six seven eight nine F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12"
            ).Split(' ');

        // Same rule: the order is part of the format.
        static readonly string[] Classes = {
            Settings.Camera, Settings.Gamepad, Settings.Controls, Settings.Keyboard,
            "TAGame.GameplaySettingsSave_TA", "TAGame.ProfileGameplaySave_TA", "TAGame.ProfileQuickChatSave_TA", "TAGame.SoundSettingsSave_TA" };

        /// <summary>
        /// What may travel from one player to another. Free text, identifiers and unknown content stay
        /// with their owner (a device name, for example).
        /// </summary>
        public static bool IsPortable(Prop p)
        {
            if (!NameOk.IsMatch(p.Name) || (p.Extra != null && !NameOk.IsMatch(p.Extra))) return false;
            if (p.Kids != null) return p.Kids.All(IsPortable);
            if (p.Items != null) return p.Items.All(i => i.All(IsPortable));
            if (p.Type == "StructProperty") return Prop.IsRawStruct(p.Extra) && p.Raw.Length == (p.Extra == "Guid" ? 16 : 12);
            if (p.Type == "NameProperty" || (p.Type == "ByteProperty" && p.Extra != "None")) return NameOk.IsMatch(p.Text);
            return p.Type != "ArrayProperty" && Types.Contains(p.Type);
        }

        // ------------------------------------------------------------ writing

        /// <param name="omitted">Settings that were not understood, so not in the code (free text never is).</param>
        public static string Create(string name, Settings settings, out List<string> omitted)
        {
            omitted = new List<string>();
            var plain = new MemoryStream();
            var w = new Writer(plain);
            w.Text(CleanName(name));
            var objects = settings.Objects.Where(o => Classes.Contains(o.Key)).ToList();
            if (objects.Count == 0) throw new UserError("This profile only contains video settings: they depend on the PC and can't be shared or exported.");
            w.Out.Write((byte)objects.Count);
            foreach (var o in objects)
            {
                omitted.AddRange(o.Value.Where(p => !IsPortable(p) && p.Type != "StrProperty").Select(p => p.Name));
                w.Out.Write((byte)Array.IndexOf(Classes, o.Key));
                w.List(o.Value.Where(IsPortable).ToList());
            }
            byte[] data = plain.ToArray();

            var packed = new MemoryStream();
            packed.Write(BitConverter.GetBytes(SaveFile.Crc(data)), 0, 4);
            using (var z = new DeflateStream(packed, CompressionLevel.Optimal, true)) z.Write(data, 0, data.Length);
            // Standard Base64: no "_" or "*", which Discord and WhatsApp treat as formatting.
            string code = "RLP1." + Convert.ToBase64String(packed.ToArray()).TrimEnd('=') + ".";
            string ignored;
            Read(code, out ignored); // a code we hand out must be readable
            return code;
        }

        sealed class Writer
        {
            public readonly BinaryWriter Out;
            readonly Dictionary<string, int> known = new Dictionary<string, int>();

            public Writer(Stream s)
            {
                Out = new BinaryWriter(s);
                foreach (string word in Words) if (!known.ContainsKey(word)) known[word] = known.Count;
            }

            void Number(uint n)
            {
                while (n > 127) { Out.Write((byte)(n | 128)); n >>= 7; }
                Out.Write((byte)n);
            }

            public void Text(string s)
            {
                int index;
                if (known.TryGetValue(s, out index)) { Number((uint)index + 1); return; }
                byte[] b = Encoding.UTF8.GetBytes(s);
                Number(0); Number((uint)b.Length); Out.Write(b);
                known[s] = known.Count;
            }

            public void List(List<Prop> list)
            {
                foreach (var p in list)
                {
                    Text(p.Name);
                    Out.Write((byte)Array.IndexOf(Types, p.Type));
                    Number((uint)p.Index);
                    if (p.Extra != null) Text(p.Extra);
                    if (p.Kids != null) List(p.Kids);
                    else if (p.Items != null) { Number((uint)p.Items.Count); foreach (var i in p.Items) List(i); }
                    else if (p.Type == "NameProperty" || (p.Type == "ByteProperty" && p.Extra != "None")) Text(p.Text);
                    else Out.Write(p.Raw);
                }
                Text("None");
            }
        }

        // ------------------------------------------------------------ reading

        public static bool LooksLikeCode(string text) { return text != null && text.Contains("RLP1."); }

        public static Settings Read(string text, out string name)
        {
            name = null;
            if (!LooksLikeCode(text) || text.Length > 200000) throw new UserError("No settings code found. A code starts with “RLP1.”.");
            var m = Pattern.Match(text);
            if (!m.Success) throw new UserError("The code is incomplete: it must end with a dot. Copy the whole message again.");
            try
            {
                string b64 = Regex.Replace(m.Groups[1].Value, @"\s", "");
                byte[] packed = Convert.FromBase64String(b64.PadRight((b64.Length + 3) / 4 * 4, '='));
                byte[] data = Inflate(packed);
                if (SaveFile.Crc(data) != BitConverter.ToUInt32(packed, 0)) throw new InvalidDataException();

                var r = new Reader(data);
                name = CleanName(r.Text(false));
                var s = new Settings();
                int count = r.In.ReadByte();
                for (int i = 0; i < count; i++)
                {
                    int c = r.In.ReadByte();
                    if (c >= Classes.Length || s.Objects.ContainsKey(Classes[c])) throw new InvalidDataException();
                    s.Objects[Classes[c]] = r.List(0);
                }
                if (count == 0 || r.In.BaseStream.Position != data.Length) throw new InvalidDataException();
                return s;
            }
            catch (UserError) { throw; }
            catch (Exception) { throw new UserError("This code is damaged. Ask for it to be copied and sent again."); }
        }

        static byte[] Inflate(byte[] packed)
        {
            var output = new MemoryStream();
            using (var z = new DeflateStream(new MemoryStream(packed, 4, packed.Length - 4), CompressionMode.Decompress))
            {
                var buffer = new byte[8192];
                for (int n; (n = z.Read(buffer, 0, buffer.Length)) > 0;)
                {
                    output.Write(buffer, 0, n);
                    if (output.Length > MaxPlain) throw new InvalidDataException();
                }
            }
            return output.ToArray();
        }

        public static string CleanName(string s)
        {
            s = new string((s ?? "").Where(c => !char.IsControl(c) && !char.IsSurrogate(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
            if (s.Length > 40) s = s.Substring(0, 40).Trim();
            return s.Length == 0 ? "Unnamed" : s;
        }

        sealed class Reader
        {
            public readonly BinaryReader In;
            readonly List<string> known = Words.Distinct().ToList();
            int props;

            public Reader(byte[] data) { In = new BinaryReader(new MemoryStream(data)); }

            int Number(int max)
            {
                long n = 0;
                for (int shift = 0; shift < 35; shift += 7)
                {
                    byte b = In.ReadByte();
                    n |= (long)(b & 127) << shift;
                    if (b < 128) { if (n > max) throw new InvalidDataException(); return (int)n; }
                }
                throw new InvalidDataException();
            }

            public string Text(bool identifier)
            {
                int index = Number(1 << 20);
                string s;
                if (index > 0) { if (index > known.Count) throw new InvalidDataException(); s = known[index - 1]; }
                else
                {
                    int length = Number(MaxText * 4);
                    s = new UTF8Encoding(false, true).GetString(In.ReadBytes(length));
                    known.Add(s);
                }
                if (identifier && !NameOk.IsMatch(s)) throw new InvalidDataException();
                return s;
            }

            public List<Prop> List(int depth)
            {
                if (depth > 4) throw new InvalidDataException();
                var list = new List<Prop>();
                var seen = new HashSet<string>();
                while (true)
                {
                    string name = Text(true);
                    if (name == "None") return list;
                    if (++props > MaxProps) throw new InvalidDataException();
                    int type = In.ReadByte();
                    if (type >= Types.Length) throw new InvalidDataException();
                    var p = new Prop { Name = name, Type = Types[type], Index = Number(255) };
                    if (!seen.Add(p.Name + "/" + p.Index)) throw new InvalidDataException();
                    switch (p.Type)
                    {
                        case "BoolProperty": p.Raw = Bytes(1); if (p.Raw[0] > 1) throw new InvalidDataException(); break;
                        case "IntProperty": p.Raw = Bytes(4); break;
                        case "FloatProperty": p.Raw = Bytes(4); Check(p); break;
                        case "NameProperty": p.Raw = Prop.StringBytes(Text(true)); break;
                        case "ByteProperty":
                            p.Extra = Text(true);
                            p.Raw = p.Extra == "None" ? Bytes(1) : Prop.StringBytes(Text(true));
                            break;
                        case "StructProperty":
                            p.Extra = Text(true);
                            if (Prop.IsRawStruct(p.Extra)) p.Raw = Bytes(p.Extra == "Guid" ? 16 : 12);
                            else p.Kids = List(depth + 1);
                            break;
                        default:
                            p.Items = new List<List<Prop>>();
                            for (int n = Number(2000); n > 0; n--) p.Items.Add(List(depth + 1));
                            break;
                    }
                    list.Add(p);
                }
            }

            byte[] Bytes(int n)
            {
                byte[] b = In.ReadBytes(n);
                if (b.Length != n) throw new EndOfStreamException();
                return b;
            }

            static void Check(Prop p)
            {
                float v = p.Float;
                if (float.IsNaN(v) || Math.Abs(v) > 1e6f) throw new InvalidDataException();
                float[] range;
                if (Ranges.TryGetValue(p.Name, out range) && (v < range[0] - 0.001f || v > range[1] + 0.001f))
                    throw new UserError("Code rejected: it contains a value the game doesn't allow (" + p.Name + " = " + v.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").");
            }
        }
    }
}
