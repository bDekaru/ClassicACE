using System.IO;
using System.Linq;

using ACE.DatLoader.FileTypes;

namespace ACE.DatBuilder
{
    /// <summary>
    /// The effects and sounds the server plays by number (PlayScript, Sound) that the EoR added after 2005: the default script table (0x34000004) and the default sound table (0x20000001) get the
    /// entries the EoR tables have and the 2005 ones lack (bleeding and dirty fighting, void curses, Aetheria, augmentations, and the void sounds). The scripts, emitters and waves they name are in the
    /// dat already; the step stops if one is not.
    /// </summary>
    public static class EoREffectRecords
    {
        public const uint ScriptTableId = SneakScriptRecords.ScriptTableId;
        public const uint SoundTableId = 0x20000001;

        public static DatRecordStep Step(string date)
        {
            return new DatRecordStep("EoR effects and sounds the 2005 tables lack", date, c =>
            {
                var scripts = c.ReadTarget<PhysicsScriptTable>(ScriptTableId);
                var eorScripts = c.ReadSource<PhysicsScriptTable>(DatBuildRecipes.PortalBaseDat, ScriptTableId);
                var addedScripts = eorScripts.ScriptTable.Where(p => !scripts.ScriptTable.ContainsKey(p.Key)).ToList();

                foreach (var entry in addedScripts)
                {
                    foreach (var script in entry.Value.Scripts.Where(s => !c.Writer.Contains(s.ScriptId)))
                        throw new InvalidDataException($"Effect {entry.Key} names script {script.ScriptId:X8}, which the dat does not have.");

                    scripts.ScriptTable.Add(entry.Key, entry.Value);
                }

                c.Write(ScriptTableId, scripts.Pack(), "physics script table with the EoR effects", true);

                var sounds = c.ReadTarget<SoundTable>(SoundTableId);
                var eorSounds = c.ReadSource<SoundTable>(DatBuildRecipes.PortalBaseDat, SoundTableId);
                var addedSounds = eorSounds.Data.Where(p => !sounds.Data.ContainsKey(p.Key)).ToList();

                foreach (var entry in addedSounds)
                {
                    foreach (var wave in entry.Value.Data.Where(w => !c.Writer.Contains(w.SoundId)))
                        throw new InvalidDataException($"Sound {entry.Key} names wave {wave.SoundId:X8}, which the dat does not have.");

                    sounds.Data.Add(entry.Key, entry.Value);
                }

                c.Write(SoundTableId, sounds.Pack(), "sound table with the EoR sounds", true);

                c.Log.Add($"{addedScripts.Count} effects and {addedSounds.Count} sounds added");
            });
        }
    }
}
