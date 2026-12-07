using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;

namespace ACE.Server.WorldObjects
{
    /// <summary>
    /// Monster-specific properties
    /// </summary>
    partial class Creature
    {
        public int AiOptions
        {
            get => GetProperty(PropertyInt.AiOptions) ?? 0;
            set { if (value == 0) RemoveProperty(PropertyInt.AiOptions); else SetProperty(PropertyInt.AiOptions, value); }
        }

        /// <summary>
        /// True if this creature runs the CustomDM monster AI (the CustomDM_ files in WorldObjects/CustomDM) instead of the classic one.
        /// Chosen anew each time it wakes up (see ChooseMonsterAI).
        /// </summary>
        public bool UsesCustomDMAI { get; private set; } = ACE.Common.ConfigManager.Config.Server.WorldRuleset == ACE.Common.Ruleset.CustomDM;

        public bool CanOpenDoors => (AiOptions & (int)AiOption.CanOpenDoors) != 0;

        public bool UsedRangedAttacks = false;
        public bool UsedSpells = false;
    }
}
