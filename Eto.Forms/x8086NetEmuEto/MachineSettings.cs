using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using x8086NetEmu;

namespace x8086NetEmuEto {
    public enum MachineTypes { Auto, PC5150, XT5160 }
    public enum VideoCards { VGA, CGA }
    public enum SoundCards { None, AdLib, SoundBlaster }

    public sealed record DriveSettings(string Image, bool ReadOnly);

    // Everything that defines the emulated machine, stored in settings.dat (which the legacy frontends also read, so
    // the elements they share keep their names and places). Immutable: the Settings window builds an edited copy.
    //
    // settings.dat isn't part of the repository: a fresh clone (or a deleted file) starts from these defaults. C: is the
    // bundled FreeDOS disk; its working copy, disks/freedos.img, is created from freedos-dist.img the first time it's
    // mounted (see DiskImage).
    public sealed record MachineSettings {
        public const int FirstHardDisk = 128;
        public const string DefaultBios = "./roms/pcxtbios.rom";

        // The zoom levels offered in the menu and in the Settings window
        public static readonly ImmutableArray<double> ZoomLevels = [0.25, 0.5, 1, 1.5, 2, 2.5, 3, 4];

        public MachineTypes Machine { get; init; } = MachineTypes.Auto;
        public string Bios { get; init; } = DefaultBios;
        public bool RomBasic { get; init; } = true;
        public bool V20 { get; init; } = true;
        public double Clock { get; init; } = 4_770_000;
        public double Speed { get; init; } = 1;
        public int MemoryKB { get; init; } = X8086.MAX_MEMORY_KB;

        public VideoCards Video { get; init; } = VideoCards.VGA;
        public double Zoom { get; init; } = 2;
        public SoundCards Sound { get; init; } = SoundCards.SoundBlaster;
        public int SoundBlasterIrq { get; init; } = 5;
        public int SoundBlasterDma { get; init; } = 1;
        public bool Mouse { get; init; } = true;
        public double MouseSpeed { get; init; } = 1; // 1 = the guest pointer moves as fast as the host's

        public bool EmulateInt13 { get; init; } = true;
        // By BIOS drive number: 0 = A:, 1 = B:, 128 = C:, 129 = D:...
        public ImmutableSortedDictionary<int, DriveSettings> Drives { get; init; } =
            ImmutableSortedDictionary<int, DriveSettings>.Empty.Add(FirstHardDisk, new DriveSettings("./disks/freedos.img", false));

        private static string FileName => X8086.FixPath("settings.dat");

        #region ROM images
        // A system BIOS ends at the top of the address space, where the CPU starts: 16 bytes before the end there is
        // always a far jump
        public static bool IsSystemBios(string fileName) {
            try {
                long size = new FileInfo(fileName).Length;
                if(size < 0x1000 || size > 0x10000) return false;
                byte[] rom = File.ReadAllBytes(fileName);
                return rom[^16] == 0xEA;
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                return false;
            }
        }

        // The release date most BIOSes carry at FFFF:0005, or null
        public static string BiosDate(string fileName) {
            if(!IsSystemBios(fileName)) return null;
            string date = Encoding.ASCII.GetString(File.ReadAllBytes(fileName)[^11..^3]);
            return date.Length == 8 && date[2] == '/' && date[5] == '/' ? date : null;
        }

        // The 5150 and the 5160 wire their configuration switches differently, so the machine has to match the BIOS.
        // The model byte isn't enough to tell: some XT clones (e.g. Award's) use the PC's.
        public static X8086.Models DetectModel(string fileName) {
            if(!IsSystemBios(fileName)) return X8086.Models.IBMPC_5160;
            byte[] rom = File.ReadAllBytes(fileName);
            bool isIbmPC = rom[^2] == 0xFF && Encoding.ASCII.GetString(rom).Contains("COPR. IBM");
            return isIbmPC ? X8086.Models.IBMPC_5150 : X8086.Models.IBMPC_5160;
        }

        public X8086.Models Model => Machine switch {
            MachineTypes.PC5150 => X8086.Models.IBMPC_5150,
            MachineTypes.XT5160 => X8086.Models.IBMPC_5160,
            _ => DetectModel(X8086.FixPath(Bios))
        };
        #endregion

        // Files inside the emulator's folder are stored relative to it, so the folder can be moved
        public static string ToStoredPath(string fileName) {
            string root = Path.GetFullPath(X8086.BasePath);
            if(!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
            string full = FullPath(fileName);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? "./" + Path.GetRelativePath(root, full).Replace('\\', '/') : full;
        }

        public static string FullPath(string fileName) {
            try {
                return Path.GetFullPath(X8086.FixPath(fileName));
            } catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException) {
                return fileName;
            }
        }

        public static string DriveName(int index) => index < FirstHardDisk ? $"{(char)('A' + index)}:" : $"{(char)('C' + index - FirstHardDisk)}:";

        // What differs from the settings a running machine was built with that can't be changed while it runs. Hard disks
        // are included: DOS caches their contents and would write the old disk's directory to the new one.
        public IReadOnlyList<string> ChangesNeedingRestart(MachineSettings running) {
            List<string> changes = [];
            void Check(bool changed, string name) { if(changed) changes.Add(name); }

            Check(Model != running.Model, "machine type");
            Check(FullPath(Bios) != FullPath(running.Bios), "BIOS");
            Check(RomBasic != running.RomBasic, "ROM BASIC");
            Check(V20 != running.V20, "processor");
            Check(MemoryKB != running.MemoryKB, "memory");
            Check(Video != running.Video, "video card");
            Check(Sound != running.Sound || (Sound == SoundCards.SoundBlaster &&
                  (SoundBlasterIrq != running.SoundBlasterIrq || SoundBlasterDma != running.SoundBlasterDma)), "sound card");
            Check(Mouse != running.Mouse, "mouse");
            Check(EmulateInt13 != running.EmulateInt13, "disk access");
            Check(!HardDisks(this).SequenceEqual(HardDisks(running)), "hard disks");
            return changes;

            static IEnumerable<KeyValuePair<int, DriveSettings>> HardDisks(MachineSettings s) => s.Drives.Where(d => d.Key >= FirstHardDisk);
        }

        #region settings.dat
        // Missing or invalid values fall back to their defaults
        public static MachineSettings Load() {
            MachineSettings def = new();
            XElement xml;
            try {
                if(!File.Exists(FileName)) {
                    def.Save();
                    return def;
                }
                xml = XDocument.Load(FileName).Element("settings");
                if(xml == null) return def;
            } catch(Exception ex) {
                X8086.Notify("Unable to read settings.dat: {0}", X8086.NotificationReasons.Err, ex.Message);
                return def;
            }

            XElement machine = xml.Element("machine");
            XElement extras = xml.Element("extras");

            ImmutableSortedDictionary<int, DriveSettings> drives = ImmutableSortedDictionary<int, DriveSettings>.Empty;
            foreach(XElement d in xml.Elements("floppies").Elements("floppy").Concat(xml.Elements("disks").Elements("disk"))) {
                int index = Int(d, "index", -1);
                string image = d.Element("image")?.Value;
                if(index is >= 0 and < 512 && !string.IsNullOrWhiteSpace(image)) drives = drives.SetItem(index, new DriveSettings(image, Bool(d, "readOnly", false)));
            }

            string bios = machine?.Element("bios")?.Value;
            return new MachineSettings {
                Machine = Enumeration(machine, "type", def.Machine),
                Bios = string.IsNullOrWhiteSpace(bios) ? def.Bios : bios,
                RomBasic = Bool(machine, "romBasic", def.RomBasic),
                V20 = Bool(extras, "v20", def.V20),
                Clock = Math.Clamp(Number(xml, "clockSpeed", def.Clock), 1_000_000, 1_000_000_000),
                Speed = Math.Clamp(Number(xml, "simulationMultiplier", def.Speed), 0.1, 10),
                MemoryKB = Math.Clamp(Int(machine, "memory", def.MemoryKB), 64, X8086.MAX_MEMORY_KB),
                Video = Enumeration(machine, "video", def.Video),
                Zoom = Math.Clamp(Number(xml, "videoZoom", def.Zoom), 0.25, 8),
                Sound = Enumeration(machine, "sound", def.Sound),
                SoundBlasterIrq = Int(machine, "soundBlasterIrq", 0) is int irq and (3 or 5 or 7) ? irq : def.SoundBlasterIrq,
                SoundBlasterDma = Int(machine, "soundBlasterDma", 0) is int dma and (1 or 3) ? dma : def.SoundBlasterDma,
                Mouse = Bool(machine, "mouse", def.Mouse),
                MouseSpeed = Math.Clamp(Number(machine, "mouseSpeed", def.MouseSpeed), 0.1, 5),
                EmulateInt13 = Bool(extras, "emulateINT13", def.EmulateInt13),
                Drives = drives
            };
        }

        // Only replaces the elements it owns: anything else in the file is preserved
        public bool Save() {
            try {
                XDocument doc = File.Exists(FileName) ? XDocument.Load(FileName) : new XDocument(new XElement("settings"));
                XElement xml = doc.Element("settings") ?? throw new InvalidDataException("Unexpected contents");

                Set(xml, "simulationMultiplier", Speed);
                Set(xml, "clockSpeed", Clock);
                Set(xml, "videoZoom", Zoom);

                XElement machine = Child(xml, "machine");
                Set(machine, "type", Machine);
                Set(machine, "bios", Bios);
                Set(machine, "romBasic", RomBasic);
                Set(machine, "memory", MemoryKB);
                Set(machine, "video", Video);
                Set(machine, "sound", Sound);
                Set(machine, "soundBlasterIrq", SoundBlasterIrq);
                Set(machine, "soundBlasterDma", SoundBlasterDma);
                Set(machine, "mouse", Mouse);
                Set(machine, "mouseSpeed", MouseSpeed);

                Child(xml, "floppies").ReplaceNodes(Drives.Where(d => d.Key < FirstHardDisk).Select(d => DriveElement("floppy", d.Key, d.Value)));
                Child(xml, "disks").ReplaceNodes(Drives.Where(d => d.Key >= FirstHardDisk).Select(d => DriveElement("disk", d.Key, d.Value)));

                XElement extras = Child(xml, "extras");
                Set(extras, "emulateINT13", EmulateInt13);
                Set(extras, "v20", V20);
                // The legacy frontends expect these to exist
                foreach(string name in new[] { "consoleVisible", "debuggerVisible" }) if(extras.Element(name) == null) Set(extras, name, false);

                doc.Save(FileName);
                return true;
            } catch(Exception ex) {
                X8086.Notify("Unable to save settings.dat: {0}", X8086.NotificationReasons.Err, ex.Message);
                return false;
            }
        }

        private static XElement DriveElement(string name, int index, DriveSettings d) => new(name,
            new XElement("letter", DriveName(index)[..1]),
            new XElement("index", index),
            new XElement("image", d.Image),
            new XElement("readOnly", d.ReadOnly.ToString()));

        private static XElement Child(XElement parent, string name) {
            XElement e = parent.Element(name);
            if(e == null) parent.Add(e = new XElement(name));
            return e;
        }

        // Numbers are stored culture-invariant
        private static void Set(XElement parent, string name, object value) =>
            parent.SetElementValue(name, value is bool b ? (b ? "true" : "false") : Convert.ToString(value, CultureInfo.InvariantCulture));

        private static bool Bool(XElement parent, string name, bool def) => bool.TryParse(parent?.Element(name)?.Value, out bool v) ? v : def;

        private static int Int(XElement parent, string name, int def) =>
            int.TryParse(parent?.Element(name)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

        private static double Number(XElement parent, string name, double def) =>
            double.TryParse(parent?.Element(name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : def;

        private static T Enumeration<T>(XElement parent, string name, T def) where T : struct, Enum =>
            Enum.TryParse(parent?.Element(name)?.Value, true, out T v) && Enum.IsDefined(v) ? v : def;
        #endregion
    }
}
