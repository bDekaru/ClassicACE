namespace CustomDM.ClientMod
{
    public sealed class CustomDmSettings
    {
        public string ClientVersion { get; set; } = "c119";
        public bool LandscapeDetailTextures { get; set; } = true;
        public bool Use2005TextureRescaling { get; set; } = true;
        public bool UseFourLevelTextureDetailMenus { get; set; } = true;

        public int EncumbranceStrengthBonus { get; set; } = 40;
        public float RunRateDivisor { get; set; } = 1.5f;
        public float JumpHeightDivisor { get; set; } = 1.5f;

        public bool EnableSpellFormulaV4 { get; set; } = true;
        public bool AllowShieldWithAnyWeapon { get; set; } = true;
        public bool AllowTrinketSwitching { get; set; } = true;
        public bool DisableRecklessnessIndicator { get; set; } = true;
        public bool QueryItemManaOnOverworldTargets { get; set; } = true;
        public bool SuppressClientSpellExpiredMessage { get; set; } = true;
        public bool EnableCustomMovementPatches { get; set; } = true;

        public bool ShowHungerTicks { get; set; } = true;
        public bool EnableTreasureMapTab { get; set; } = true;

        public bool HideBaseShieldLevel { get; set; } = true;
        public bool ShieldLevelCoversFront { get; set; } = true;
        public bool UnknownBurdenQuestionMarks { get; set; } = true;
        public bool StripDefenseImbuePlusOne { get; set; } = true;
        public bool NetherToResistanceRending { get; set; } = true;
        public bool WholeIntegerWeaponDamage { get; set; } = true;
        public bool HideUnenchantableLegend { get; set; } = true;
        public bool PklToHardcoreKillerText { get; set; } = true;
        public bool VoidMagicToAny { get; set; } = true;
        public bool AnyMagicSkillName { get; set; } = true;
        public bool ShowShieldCleavingProperty { get; set; } = true;
        public bool ShortAllResistanceCleaving { get; set; } = true;
        public bool RemoveHouseRepurchaseWarning { get; set; } = true;
        public bool HideClientSkillFormula { get; set; } = true;

        public bool HideChargenSkillBonusText { get; set; } = true;
        public bool LimitRandomHeritageToOriginalThree { get; set; } = true;
        public string StarterTownSanamarLabel { get; set; } = "Other";
    }
}
