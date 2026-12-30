using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace RLProfils
{
    /// <summary>An error whose message is meant for the user.</summary>
    public sealed class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    public sealed class SaveObject
    {
        public string Type;
        public uint Index;
        public byte[] Data; // includes the FFFFFFFF marker
    }

    /// <summary>
    /// .save container: u32 length, u32 CRC, then AES-256-ECB. Decrypted: header, object blob,
    /// type table. Format documented by RocketRP (MIT) and nixwrap (MIT).
    /// </summary>
    public sealed class SaveFile
    {
        const uint Foosball = 0xF005BA11, Magic = 0x7FFFFFFF, CrcSeed = 0xEFCBF201, Poly = 0x04C11DB7;
        const int MaxSize = 64 * 1024 * 1024;

        static readonly byte[] Key = {
            0xD7,0x8C,0x32,0x4A,0x94,0x42,0x94,0x3C,0x6D,0x65,0xCE,0x98,0x81,0x85,0x4C,0x41,
            0x68,0x99,0x22,0x0C,0xC7,0xA1,0x46,0x40,0x93,0x9B,0x96,0x3C,0x93,0x2A,0x6F,0xAF };

        static readonly uint[] CrcTable = MakeTable();

        public int Engine, Licensee, TypeVersion;
        public byte[] Root;
        public List<SaveObject> Objects = new List<SaveObject>();

        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i << 24;
                for (int k = 0; k < 8; k++) c = (c & 0x80000000) != 0 ? (c << 1) ^ Poly : c << 1;
                t[i] = c;
            }
            return t;
        }

        public static uint Crc(byte[] data)
        {
            uint crc = ~CrcSeed;
            foreach (byte b in data) crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ b];
            return ~crc;
        }

        static byte[] Aes(byte[] data, bool encrypt)
        {
            using (var aes = new AesCryptoServiceProvider { Mode = CipherMode.ECB, Padding = PaddingMode.None, KeySize = 256, Key = Key })
            using (var tx = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor())
                return tx.TransformFinalBlock(data, 0, data.Length);
        }

        public static SaveFile Parse(byte[] file)
        {
            if (file.Length < 40 || file.Length > MaxSize) throw new InvalidDataException("unexpected file size");
            uint length = BitConverter.ToUInt32(file, 0);
            if (length % 16 != 0 || length + 8L != file.Length) throw new InvalidDataException("invalid encrypted length");
            var cipher = new byte[length];
            Buffer.BlockCopy(file, 8, cipher, 0, cipher.Length);
            if (Crc(cipher) != BitConverter.ToUInt32(file, 4)) throw new InvalidDataException("bad checksum");

            using (var r = new BinaryReader(new MemoryStream(Aes(cipher, false))))
            {
                if (r.ReadUInt32() != Foosball || r.ReadUInt32() != Magic) throw new InvalidDataException("unknown header");
                var s = new SaveFile { Engine = r.ReadInt32(), Licensee = r.ReadInt32(), TypeVersion = r.ReadInt32() };
                int blobLength = r.ReadInt32() - 4;
                if (blobLength < 0 || blobLength > file.Length) throw new InvalidDataException("invalid data block");
                byte[] blob = r.ReadBytes(blobLength);
                int count = r.ReadInt32();
                if (count < 0 || count > 100000) throw new InvalidDataException("invalid object count");

                var starts = new int[count + 1];
                for (int i = 0; i < count; i++)
                {
                    s.Objects.Add(new SaveObject { Type = Prop.ReadString(r) });
                    starts[i] = checked((int)r.ReadUInt32()) - 4;
                    s.Objects[i].Index = r.ReadUInt32();
                }
                starts[count] = blob.Length;
                if (starts[0] < 0 || starts[0] > blob.Length) throw new InvalidDataException("invalid object offset");
                s.Root = blob.Take(starts[0]).ToArray();
                for (int i = 0; i < count; i++)
                {
                    int size = starts[i + 1] - starts[i];
                    if (starts[i] < 0 || size < 4 || starts[i + 1] > blob.Length) throw new InvalidDataException("invalid object offset");
                    s.Objects[i].Data = new byte[size];
                    Buffer.BlockCopy(blob, starts[i], s.Objects[i].Data, 0, size);
                }
                return s;
            }
        }

        public byte[] Build()
        {
            var plain = new MemoryStream();
            var w = new BinaryWriter(plain);
            w.Write(Foosball); w.Write(Magic); w.Write(Engine); w.Write(Licensee); w.Write(TypeVersion);
            w.Write(Root.Length + Objects.Sum(o => o.Data.Length) + 4);
            w.Write(Root);
            foreach (var o in Objects) w.Write(o.Data);
            w.Write(Objects.Count);
            int at = Root.Length;
            foreach (var o in Objects)
            {
                Prop.WriteString(w, o.Type);
                w.Write((uint)(at + 4));
                w.Write(o.Index);
                at += o.Data.Length;
            }
            while (plain.Length % 16 != 0) w.Write((byte)0);

            byte[] cipher = Aes(plain.ToArray(), true);
            var file = new byte[cipher.Length + 8];
            BitConverter.GetBytes((uint)cipher.Length).CopyTo(file, 0);
            BitConverter.GetBytes(Crc(cipher)).CopyTo(file, 4);
            cipher.CopyTo(file, 8);
            return file;
        }

        /// <summary>The game's save counter; -1 if it cannot be found.</summary>
        public long Tick
        {
            get
            {
                try
                {
                    var p = Prop.ParseObject(Root).FirstOrDefault(x => x.Name == "SaveTick" && x.Type == "IntProperty");
                    return p == null ? -1 : BitConverter.ToInt32(p.Raw, 0);
                }
                catch (Exception) { return -1; }
            }
        }

        /// <summary>
        /// The object of this class that belongs to the main player. When a second local player exists,
        /// the class appears twice: follow the object list of the first profile.
        /// </summary>
        public SaveObject Find(string type)
        {
            var all = Objects.Where(o => o.Type == type).ToList();
            if (all.Count < 2) return all.FirstOrDefault();
            foreach (var profile in Objects.Where(o => o.Type == "TAGame.Profile_TA"))
            {
                var props = Prop.ParseObject(profile.Data);
                if (props.Any(p => p.Name == "LocalId" && p.Raw != null && p.Raw.Any(b => b != 0))) continue;
                var list = props.FirstOrDefault(p => p.Name == "SaveObjects" && p.Type == "ArrayProperty" && p.Raw != null);
                if (list == null) continue;
                var owned = new List<SaveObject>();
                for (int i = 4; i + 4 <= list.Raw.Length; i += 4)
                {
                    int index = BitConverter.ToInt32(list.Raw, i);
                    if (index >= 0 && index < Objects.Count && Objects[index].Type == type) owned.Add(Objects[index]);
                }
                if (owned.Count == 1) return owned[0];
            }
            throw new UserError("Several local players are saved on this account and I can't tell which one is you.");
        }
    }

    /// <summary>A UE3 property. Anything not understood stays as raw bytes and is written back as is.</summary>
    public sealed class Prop
    {
        public string Name, Type, Extra; // Extra: name of the enum or struct
        public int Index;
        public byte[] Raw;
        public List<Prop> Kids;          // StructProperty
        public List<List<Prop>> Items;   // ArrayProperty of structs

        static readonly Encoding Ansi = Encoding.GetEncoding(28591);
        static readonly byte[] Header = { 255, 255, 255, 255 };

        public static string ReadString(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n == 0) return "";
            if (n > 1 << 20 || n < -(1 << 20)) throw new InvalidDataException("text too long");
            byte[] b = r.ReadBytes(n > 0 ? n : -n * 2);
            if (b.Length != (n > 0 ? n : -n * 2)) throw new EndOfStreamException();
            return n > 0 ? Ansi.GetString(b, 0, n - 1) : Encoding.Unicode.GetString(b, 0, b.Length - 2);
        }

        public static void WriteString(BinaryWriter w, string s)
        {
            if (s.Length == 0) { w.Write(0); return; }
            if (s.All(c => c < 256)) { w.Write(s.Length + 1); w.Write(Ansi.GetBytes(s)); w.Write((byte)0); }
            else { w.Write(-(s.Length + 1)); w.Write(Encoding.Unicode.GetBytes(s)); w.Write((short)0); }
        }

        public static byte[] StringBytes(string s)
        {
            var m = new MemoryStream();
            WriteString(new BinaryWriter(m), s);
            return m.ToArray();
        }

        public static bool IsRawStruct(string name) { return name == "Vector" || name == "Rotator" || name == "Guid"; }

        static List<Prop> ReadList(BinaryReader r, int depth)
        {
            if (depth > 12) throw new InvalidDataException("structure too deep");
            var list = new List<Prop>();
            while (true)
            {
                string name = ReadString(r);
                if (name == "None") return list;
                var p = new Prop { Name = name, Type = ReadString(r) };
                if (!p.Type.EndsWith("Property")) throw new InvalidDataException("unknown property type");
                int size = r.ReadInt32();
                p.Index = r.ReadInt32();
                long left = r.BaseStream.Length - r.BaseStream.Position;
                if (size < 0 || size > left) throw new InvalidDataException("invalid property size");
                if (p.Type == "BoolProperty") size = 1;
                if (p.Type == "StructProperty" || p.Type == "ByteProperty") p.Extra = ReadString(r);
                p.Raw = r.ReadBytes(size);
                if (p.Raw.Length != size) throw new EndOfStreamException();
                if (p.Type == "StructProperty" && !IsRawStruct(p.Extra)) p.TryNest(depth, false);
                if (p.Type == "ArrayProperty") p.TryNest(depth, true);
                list.Add(p);
            }
        }

        /// <summary>Interprets the content if it round-trips exactly; otherwise leaves it as raw bytes.</summary>
        void TryNest(int depth, bool array)
        {
            try
            {
                var r = new BinaryReader(new MemoryStream(Raw));
                var items = new List<List<Prop>>();
                int count = array ? r.ReadInt32() : 1;
                if (count < 0 || count > 100000) return;
                for (int i = 0; i < count; i++) items.Add(ReadList(r, depth + 1));
                if (r.BaseStream.Position != Raw.Length) return;
                if (array) Items = items; else Kids = items[0];
                if (!Content().SequenceEqual(Raw)) { Items = null; Kids = null; return; }
                Raw = null;
            }
            catch (IOException) { }            // includes EndOfStream
            catch (InvalidDataException) { }
        }

        byte[] Content()
        {
            if (Raw != null && Kids == null && Items == null) return Raw;
            var m = new MemoryStream();
            var w = new BinaryWriter(m);
            if (Items != null) { w.Write(Items.Count); foreach (var i in Items) WriteList(w, i); }
            else WriteList(w, Kids);
            return m.ToArray();
        }

        static void WriteList(BinaryWriter w, List<Prop> list)
        {
            foreach (var p in list)
            {
                byte[] content = p.Content();
                WriteString(w, p.Name);
                WriteString(w, p.Type);
                w.Write(p.Type == "BoolProperty" ? 0 : content.Length);
                w.Write(p.Index);
                if (p.Extra != null) WriteString(w, p.Extra);
                w.Write(content);
            }
            WriteString(w, "None");
        }

        public static List<Prop> ParseObject(byte[] data)
        {
            if (!data.Take(4).SequenceEqual(Header)) throw new InvalidDataException("object without marker");
            var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
            var list = ReadList(r, 0);
            if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("extra bytes in an object");
            return list;
        }

        public static byte[] BuildObject(List<Prop> list)
        {
            var m = new MemoryStream();
            var w = new BinaryWriter(m);
            w.Write(Header);
            WriteList(w, list);
            return m.ToArray();
        }

        /// <summary>Comparable form: the order of top-level properties is meaningless.</summary>
        public static byte[] Canonical(List<Prop> list)
        {
            return BuildObject(list.OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Index).ToList());
        }

        public string Text
        {
            get { return ReadString(new BinaryReader(new MemoryStream(Raw))); }
        }

        public float Float { get { return BitConverter.ToSingle(Raw, 0); } }
    }
}
