using System.Collections.Generic;
using System.IO;
using System.Linq;

using ACE.DatLoader;
using ACE.DatLoader.Entity;
using ACE.DatLoader.FileTypes;
using ACE.Entity.Enum;

namespace ACE.DatBuilder
{
    /// <summary>
    /// Tightens the humanoid missile reload cycles on CustomDM:
    /// - ThrownWeaponCombat, ThrownShieldCombat and AtlatlCombat: drops the 13 nearly static settle frames from the draw-to-ready animation,
    ///   plays the follow-through and draw at 60 fps, and speeds up Ready-&gt;Reload to -88 fps so the server's reload timer stays in step with the client.
    /// - CrossbowCombat: builds a trimmed reload animation (0x0300F006) from 0x030004AD that removes the two mid-reload pauses (keeping the
    ///   frame-59 sound hook) and the end settle tail, played at 96 fps.
    /// </summary>
    public static class MissileReloadRecords
    {
        private record ThrowStanceSpec(uint Stance, uint ReloadAnim, uint[] AimAnims);

        private static readonly ThrowStanceSpec[] ThrowStances =
        {
            new ThrowStanceSpec((uint)MotionStance.ThrownWeaponCombat & 0xFFFF, 0x030004A0, new uint[] { 0x0300049F, 0x030004B1, 0x030004AF, 0x030004B0 }),
            new ThrowStanceSpec((uint)MotionStance.ThrownShieldCombat & 0xFFFF, 0x030008DE, new uint[] { 0x030008E5, 0x030008E3, 0x030008E4, 0x030008E2 }),
            new ThrowStanceSpec((uint)MotionStance.AtlatlCombat & 0xFFFF, 0x030004A0, new uint[] { 0x0300049F, 0x030004B1, 0x030004AF, 0x030004B0 }),
        };

        private static readonly HashSet<uint> AimCommands = new HashSet<uint>
        {
            (uint)MotionCommand.AimLevel & 0xFFFF,
            (uint)MotionCommand.AimHigh15 & 0xFFFF,
            (uint)MotionCommand.AimHigh30 & 0xFFFF,
            (uint)MotionCommand.AimHigh45 & 0xFFFF,
            (uint)MotionCommand.AimHigh60 & 0xFFFF,
            (uint)MotionCommand.AimHigh75 & 0xFFFF,
            (uint)MotionCommand.AimHigh90 & 0xFFFF,
            (uint)MotionCommand.AimLow15 & 0xFFFF,
            (uint)MotionCommand.AimLow30 & 0xFFFF,
            (uint)MotionCommand.AimLow45 & 0xFFFF,
            (uint)MotionCommand.AimLow60 & 0xFFFF,
            (uint)MotionCommand.AimLow75 & 0xFFFF,
            (uint)MotionCommand.AimLow90 & 0xFFFF,
        };

        private const uint ReadyLow = (uint)MotionCommand.Ready & 0xFFFF;
        private const uint ReloadLow = (uint)MotionCommand.Reload & 0xFFFF;
        private const int ThrowFollowThroughLowFrame = 18;
        private const int ThrowDrawHighFrame = 30;
        private const float ThrowForwardFps = 60.0f;
        private const float ThrowReverseReadyReloadFps = -88.0f;

        private const uint CrossbowStance = (uint)MotionStance.CrossbowCombat & 0xFFFF;
        private const uint CrossbowReloadSource = 0x030004AD;
        private const uint CrossbowReloadId = 0x0300F006;
        private const int CrossbowSplitFrame = 22;
        private const float CrossbowFps = 96.0f;

        public static DatRecordStep Step(string date)
        {
            return new DatRecordStep("Shortened missile reloads", date, c =>
            {
                var sourceCrossbow = c.ReadTarget<Animation>(CrossbowReloadSource);
                var trimmedFrames = new List<AnimationFrame>(109);

                // Keep lower/grab/cock (0..55), the f59 click sound frame, string pull (64..83), grip/lift (89..117), and 3 ease frames to Ready.
                for (var i = 0; i <= 55; i++)
                    trimmedFrames.Add(sourceCrossbow.PartFrames[i]);
                trimmedFrames.Add(sourceCrossbow.PartFrames[59]);
                for (var i = 64; i <= 83; i++)
                    trimmedFrames.Add(sourceCrossbow.PartFrames[i]);
                for (var i = 89; i <= 117; i++)
                    trimmedFrames.Add(sourceCrossbow.PartFrames[i]);
                trimmedFrames.Add(sourceCrossbow.PartFrames[120]);
                trimmedFrames.Add(sourceCrossbow.PartFrames[124]);
                trimmedFrames.Add(sourceCrossbow.PartFrames[128]);

                sourceCrossbow.Replace(CrossbowReloadId, trimmedFrames);
                c.Write(CrossbowReloadId, sourceCrossbow.Pack(), "trimmed crossbow reload");

                var throwSpecs = ThrowStances.ToDictionary(s => s.Stance);
                var eor = new DatDatabase(Path.Combine(c.SourceDats, DatBuildRecipes.PortalBaseDat), true);

                foreach (var id in eor.AllFiles.Keys.Where(id => id >> 24 == 0x09 && c.Writer.Contains(id)).OrderBy(id => id))
                {
                    var table = c.ReadTarget<MotionTable>(id);
                    var changed = false;

                    foreach (var (key, links) in table.Links)
                    {
                        var stance = key >> 16;
                        var from = key & 0xFFFF;

                        if (stance == CrossbowStance)
                        {
                            if (from == ReadyLow && links.TryGetValue((uint)MotionCommand.Reload, out var xbowReadyReload))
                                changed |= ReplaceAnims(xbowReadyReload.Anims, id => id == CrossbowReloadSource, 0, CrossbowSplitFrame, CrossbowFps, CrossbowReloadId);

                            if (from == ReloadLow && links.TryGetValue((uint)MotionCommand.Ready, out var xbowReloadReady))
                                changed |= ReplaceAnims(xbowReloadReady.Anims, id => id == CrossbowReloadSource, CrossbowSplitFrame, -1, CrossbowFps, CrossbowReloadId);

                            continue;
                        }

                        if (!throwSpecs.TryGetValue(stance, out var spec))
                            continue;

                        if (from == ReadyLow && links.TryGetValue((uint)MotionCommand.Reload, out var readyReload))
                            changed |= ReplaceAnims(readyReload.Anims, id => id == spec.ReloadAnim, 0, -1, ThrowReverseReadyReloadFps);

                        if (from == ReloadLow && links.TryGetValue((uint)MotionCommand.Ready, out var reloadReady))
                            changed |= ReplaceAnims(reloadReady.Anims, id => id == spec.ReloadAnim, 0, ThrowDrawHighFrame, ThrowForwardFps);

                        if (AimCommands.Contains(from))
                        {
                            if (links.TryGetValue((uint)MotionCommand.Reload, out var aimReload))
                                changed |= ReplaceAnims(aimReload.Anims, id => spec.AimAnims.Contains(id), ThrowFollowThroughLowFrame, -1, ThrowForwardFps);

                            if (links.TryGetValue((uint)MotionCommand.Ready, out var aimReady))
                            {
                                changed |= ReplaceAnims(aimReady.Anims, id => spec.AimAnims.Contains(id), ThrowFollowThroughLowFrame, -1, ThrowForwardFps);
                                changed |= ReplaceAnims(aimReady.Anims, id => id == spec.ReloadAnim, 0, ThrowDrawHighFrame, ThrowForwardFps);
                            }
                        }
                    }

                    if (changed)
                        c.Write(id, table.Pack(), "motion table with shortened missile reloads", true);
                }
            });
        }

        private static bool ReplaceAnims(List<AnimData> anims, System.Func<uint, bool> match, int lowFrame, int highFrame, float framerate, uint? newAnimId = null)
        {
            var changed = false;

            for (var i = 0; i < anims.Count; i++)
            {
                if (!match(anims[i].AnimId))
                    continue;

                var updated = anims[i].With(lowFrame, highFrame, framerate);
                if (newAnimId.HasValue)
                    updated.Remap(_ => newAnimId.Value);
                anims[i] = updated;
                changed = true;
            }

            return changed;
        }
    }
}
