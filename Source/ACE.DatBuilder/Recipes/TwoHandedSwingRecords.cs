using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

using ACE.DatLoader;
using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;

namespace ACE.DatBuilder
{
    /// <summary>
    /// EoR's two-handed attack animations strike twice. These make single swings of them: each keeps the first strike and returns to ready,
    /// either through the end of the original or, where no later pose is near enough, through generated frames. The single attack motions use them;
    /// the double and triple ones keep the originals, and a double thrust is added, which EoR's two-handed combat has none of.
    /// </summary>
    public static class TwoHandedSwingRecords
    {
        /// <param name="LastFrame">The last frame kept of the first strike.</param>
        /// <param name="ResumeFrame">The frame of the original to continue from, or 0 to blend into its last pose.</param>
        private record Swing(uint Source, uint Id, int LastFrame, int ResumeFrame);

        private static readonly Swing[] Swings =
        {
            new Swing(0x03000C28, 0x0300F000, 14, 24),    // thrust, high
            new Swing(0x03000C29, 0x0300F001, 14, 24),    // thrust, medium
            new Swing(0x03000C2A, 0x0300F002, 14, 24),    // thrust, low
            new Swing(0x03000C2B, 0x0300F003, 15, 0),     // slash, high
            new Swing(0x03000C2C, 0x0300F004, 20, 0),     // slash, medium
            new Swing(0x03000C2D, 0x0300F005, 20, 0),     // slash, low
        };

        private const int SwingFrames = 36;

        private static readonly (MotionCommand Single, MotionCommand Double)[] Thrusts =
        {
            (MotionCommand.ThrustLow, MotionCommand.DoubleThrustLow),
            (MotionCommand.ThrustMed, MotionCommand.DoubleThrustMed),
            (MotionCommand.ThrustHigh, MotionCommand.DoubleThrustHigh),
        };

        // The player skeleton. The setup model chains the right arm and the head to the left hand, and leaves the legs without a parent.
        private static readonly int[] ParentParts = { -1, 0, 1, 2, 3, 0, 5, 6, 7, 0, 9, 10, 11, 9, 13, 14, 9 };

        public static DatRecordStep Step(string date)
        {
            return new DatRecordStep("Single two-handed swings", date, c =>
            {
                foreach (var swing in Swings)
                {
                    var animation = c.ReadTarget<Animation>(swing.Source);
                    var frames = animation.PartFrames.Take(swing.LastFrame + 1).ToList();

                    if (swing.ResumeFrame > 0)
                    {
                        foreach (var frame in animation.PartFrames.Skip(swing.ResumeFrame))
                        {
                            frame.Hooks.Clear();    // the second strike and its sound
                            frames.Add(frame);
                        }
                    }
                    else
                    {
                        var from = frames[^1];
                        var to = animation.PartFrames[^1];
                        var blended = SwingFrames - frames.Count;

                        for (var i = 1; i <= blended; i++)
                            frames.Add(Blend(from, to, (float)i / blended));
                    }

                    animation.Replace(swing.Id, frames);
                    c.Write(swing.Id, animation.Pack(), "single two-handed swing");
                }

                var newIds = Swings.ToDictionary(s => s.Source, s => s.Id);
                const uint stance = (uint)MotionStance.TwoHandedSwordCombat & 0xFFFF;

                var eor = new DatDatabase(Path.Combine(c.SourceDats, DatBuildRecipes.PortalBaseDat), true);

                // The records of one type that the dat being built shares with EoR.
                IOrderedEnumerable<uint> Shared(uint type) => eor.AllFiles.Keys.Where(id => id >> 24 == type && c.Writer.Contains(id)).OrderBy(id => id);

                foreach (var id in Shared(0x09))
                {
                    var table = c.ReadTarget<MotionTable>(id);
                    var original = c.ReadTarget<MotionTable>(id);
                    var changed = false;

                    foreach (var (key, links) in table.Links.Where(l => l.Key >> 16 == stance))
                    {
                        foreach (var (command, motion) in links.ToList())
                        {
                            if (((MotionCommand)command).IsMultiStrike())
                                continue;

                            foreach (var anim in motion.Anims.Where(a => newIds.ContainsKey(a.AnimId)))
                            {
                                anim.Remap(source => newIds[source]);
                                changed = true;
                            }
                        }

                        foreach (var (single, twice) in Thrusts)
                        {
                            if (original.Links[key].TryGetValue((uint)single, out var motion))
                                changed |= links.TryAdd((uint)twice, motion);
                        }
                    }

                    if (changed)
                        c.Write(id, table.Pack(), "motion table with single two-handed swings", true);
                }

                foreach (var id in Shared(0x30))
                {
                    var table = c.ReadTarget<CombatManeuverTable>(id);
                    var added = table.CMT.Where(m => m.Style == MotionStance.TwoHandedSwordCombat && m.AttackType == AttackType.Thrust)
                        .Join(Thrusts, m => m.Motion, t => t.Single, (m, t) => m.With(AttackType.DoubleThrust, t.Double))
                        .ToList();

                    if (added.Count == 0)
                        continue;

                    table.CMT.AddRange(added);
                    c.Write(id, table.Pack(), "combat table with the two-handed double thrust", true);
                }
            });
        }

        /// <summary>A pose between two others. Parts turn about their parent's joint, because moving each on a straight line would pull the limbs apart.</summary>
        private static AnimationFrame Blend(AnimationFrame from, AnimationFrame to, float amount)
        {
            // eases out of the follow-through and into ready
            amount = amount * amount * (3 - 2 * amount);

            var result = new AnimationFrame();

            for (var i = 0; i < from.Frames.Count; i++)
            {
                var parent = i < ParentParts.Length ? ParentParts[i] : -1;

                var (fromOrigin, fromTurn) = Relative(from, i, parent);
                var (toOrigin, toTurn) = Relative(to, i, parent);

                var origin = Vector3.Lerp(fromOrigin, toOrigin, amount);
                var turn = Quaternion.Slerp(fromTurn, toTurn, amount);

                if (parent >= 0)
                {
                    var joint = result.Frames[parent];
                    origin = joint.Origin + Vector3.Transform(origin, joint.Orientation);
                    turn = joint.Orientation * turn;
                }

                result.Frames.Add(new Frame(origin, Quaternion.Normalize(turn)));
            }

            return result;
        }

        private static (Vector3 Origin, Quaternion Turn) Relative(AnimationFrame pose, int part, int parent)
        {
            var frame = pose.Frames[part];

            if (parent < 0)
                return (frame.Origin, Quaternion.Normalize(frame.Orientation));

            var toParent = Quaternion.Conjugate(Quaternion.Normalize(pose.Frames[parent].Orientation));

            return (Vector3.Transform(frame.Origin - pose.Frames[parent].Origin, toParent), toParent * Quaternion.Normalize(frame.Orientation));
        }
    }
}
