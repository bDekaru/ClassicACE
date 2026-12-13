using System.IO;

namespace ACE.DatLoader.Entity
{
    public class AnimData : IUnpackable, IPackable
    {
        public uint AnimId { get; private set; }
        public int LowFrame { get; private set; }
        public int HighFrame { get; private set; }
        /// <summary>
        /// Negative framerates play animation in reverse
        /// </summary>
        public float Framerate { get; private set; }

        public void Unpack(BinaryReader reader)
        {
            AnimId      = reader.ReadUInt32();
            LowFrame    = reader.ReadInt32();
            HighFrame   = reader.ReadInt32();
            Framerate   = reader.ReadSingle();
        }

        public void Pack(BinaryWriter writer)
        {
            writer.Write(AnimId);
            writer.Write(LowFrame);
            writer.Write(HighFrame);
            writer.Write(Framerate);
        }

        /// <summary>The same animation id with different frame bounds and framerate.</summary>
        public AnimData With(int lowFrame, int highFrame, float framerate)
        {
            return new AnimData { AnimId = AnimId, LowFrame = lowFrame, HighFrame = highFrame, Framerate = framerate };
        }

        /// <summary>Replaces the animation id by map(id).</summary>
        public void Remap(System.Func<uint, uint> map)
        {
            AnimId = map(AnimId);
        }

        public override string ToString()
        {
            return $"AnimId: {AnimId:X8}, LowFrame: {LowFrame}, HighFrame: {HighFrame}, FrameRate: {Framerate}";
        }
    }
}
