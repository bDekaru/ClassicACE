using System.Collections.Generic;

using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Logging;
using ACE.Database.Models.World;
using ACE.Entity.Enum;
using ACE.Server.Factories.Entity;

namespace ACE.Server.Factories.Tables
{
    public static class MissileSpells
    {
        private static readonly List<(SpellId spellId, float chance)> weaponMissileSpells = new List<(SpellId, float)>()
        {
            ( SpellId.SwiftKillerSelf1,  0.30f ),
            ( SpellId.DefenderSelf1,     0.25f ),
            ( SpellId.BloodDrinkerSelf1, 1.00f ),
        };

        static MissileSpells()
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset == Ruleset.CustomDM)
            {
                weaponMissileSpells = new List<(SpellId, float)>()
                {
                    //( SpellId.SwiftKillerSelf1,  0.30f ),
                    ( SpellId.DefenderSelf1,     0.25f ),
                    //( SpellId.BloodDrinkerSelf1, 1.00f ),
                };
            }
        }

        public static List<SpellId> Roll(TreasureDeath treasureDeath)
        {
            var spells = new List<SpellId>();

            foreach (var spell in weaponMissileSpells)
            {
                var rng = ThreadSafeRandom.NextInterval(treasureDeath.LootQualityMod);

                if (rng < spell.chance)
                    spells.Add(spell.spellId);
            }
            return spells;
        }
    }
}
