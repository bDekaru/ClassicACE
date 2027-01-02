using System;

using ACE.Entity.Enum.Properties;

using CustomDM.ClientMod.Patches;

using Mag_ACClient.Mods;
using Mag_ACClient.UI;

namespace CustomDM.ClientMod
{
    public sealed class Mod : HarmonyClientMod
    {
        private const PropertyFloat ExtraHealthRegenPool = (PropertyFloat)10010;
        private const PropertyFloat ExtraStaminaRegenPool = (PropertyFloat)10011;
        private const PropertyFloat ExtraManaRegenPool = (PropertyFloat)10012;

        private const uint HpMeterId = 0x100000E6u;
        private const uint StamMeterId = 0x100000ECu;
        private const uint ManaMeterId = 0x100000EEu;
        private const uint HungerTickElementId = 0x10000700u;

        public static CustomDmSettings Settings { get; private set; } = new CustomDmSettings();
        public static TreasureMapState TreasureMap { get; private set; } = TreasureMapState.Empty;

        private static float hpFoodPool;
        private static float stamFoodPool;
        private static float manaFoodPool;
        private static UiElement cachedRoot;
        private static UiElement hpMeter;
        private static UiElement stamMeter;
        private static UiElement manaMeter;
        private static UiElement hpTick;
        private static UiElement stamTick;
        private static UiElement manaTick;

        public Mod() : base("ClassicACE.CustomDM.ClientMod")
        {
        }

        protected override void OnInitialize(IModContext context)
        {
            Settings = context.Storage.LoadJson<CustomDmSettings>();
            TextureDetailOptionsSupport.ResetCache();
            TreasureMap = TreasureMapState.Empty;
            hpFoodPool = 0f;
            stamFoodPool = 0f;
            manaFoodPool = 0f;
            ClearMeterCache();

            RegisterEngineCommand("customdm", (_, hud, _) =>
            {
                hud?.AddChatMessage($"CustomDM mod active: version={Settings.ClientVersion}, strBonus=+{Settings.EncumbranceStrengthBonus}, runDiv={Settings.RunRateDivisor}, jumpDiv={Settings.JumpHeightDivisor}, v4={Settings.EnableSpellFormulaV4}.");
                return true;
            });

            RegisterEngineCustomGameEvent(TreasureMapState.GameEventId, (payload, hud, _) =>
            {
                if (!Settings.EnableTreasureMapTab)
                    return;

                TreasureMap = TreasureMapState.ParseGameEventPayload(payload);
                Logger?.Info($"Treasure map event: {(TreasureMap.HasMap ? "'" + TreasureMap.Name + "'" : "no map")}.");
                if (!TreasureMapState.SyncToHud(hud, TreasureMap, Settings.EnableTreasureMapTab))
                    Logger?.Warn("Treasure map page not found in the HUD; the portal dat may lack the treasure tab.");
            });

            RegisterEngineFrameUpdate((_, phase, _, _, client) =>
            {
                if (phase != ClientPhase.InWorld || !Settings.ShowHungerTicks || client?.Character == null)
                {
                    hpFoodPool = 0f;
                    stamFoodPool = 0f;
                    manaFoodPool = 0f;
                    return;
                }

                hpFoodPool = (float)(client.Character.GetFloat(ExtraHealthRegenPool) ?? 0.0);
                stamFoodPool = (float)(client.Character.GetFloat(ExtraStaminaRegenPool) ?? 0.0);
                manaFoodPool = (float)(client.Character.GetFloat(ExtraManaRegenPool) ?? 0.0);
            });

            RegisterHudSync(hud =>
            {
                if (hud == null)
                    return;

                EnsureMeterCache(hud.RootElement);
                SyncHungerTickElement(hpMeter, hpTick, hpFoodPool);
                SyncHungerTickElement(stamMeter, stamTick, stamFoodPool);
                SyncHungerTickElement(manaMeter, manaTick, manaFoodPool);

                if (Settings.DisableRecklessnessIndicator)
                    hud.RecklessnessTrained = false;

                if (Settings.PklToHardcoreKillerText && hud.CharacterSheet.PkStatusText == "Player Killer Lite")
                    hud.CharacterSheet.PkStatusText = "Player Killer";

                if (hud.ShowPanelsDock && hud.ActiveTab == HudPanelTab.Map)
                    TreasureMapState.SyncToHud(hud, TreasureMap, Settings.EnableTreasureMapTab);
            });

            RegisterHudOverlay((list, _, clip) =>
            {
                if (!Settings.ShowHungerTicks || list == null || cachedRoot == null)
                    return;

                DrawFallbackHungerTick(hpMeter, hpTick, hpFoodPool, list, clip);
                DrawFallbackHungerTick(stamMeter, stamTick, stamFoodPool, list, clip);
                DrawFallbackHungerTick(manaMeter, manaTick, manaFoodPool, list, clip);
            });
        }

        protected override void OnDispose()
        {
            if (hpTick != null)
                hpTick.Visible = false;
            if (stamTick != null)
                stamTick.Visible = false;
            if (manaTick != null)
                manaTick.Visible = false;

            TextureDetailOptionsSupport.ResetCache();
            TreasureMap = TreasureMapState.Empty;
            hpFoodPool = 0f;
            stamFoodPool = 0f;
            manaFoodPool = 0f;
            ClearMeterCache();
        }

        private static void EnsureMeterCache(UiElement root)
        {
            if (ReferenceEquals(cachedRoot, root))
                return;

            cachedRoot = root;
            if (root == null)
            {
                ClearMeterCache();
                return;
            }

            hpMeter = root.FindById(HpMeterId);
            stamMeter = root.FindById(StamMeterId);
            manaMeter = root.FindById(ManaMeterId);
            hpTick = hpMeter?.FindById(HungerTickElementId);
            stamTick = stamMeter?.FindById(HungerTickElementId);
            manaTick = manaMeter?.FindById(HungerTickElementId);
        }

        private static void ClearMeterCache()
        {
            cachedRoot = null;
            hpMeter = null;
            stamMeter = null;
            manaMeter = null;
            hpTick = null;
            stamTick = null;
            manaTick = null;
        }

        private static void SyncHungerTickElement(UiElement meter, UiElement tick, float foodPool)
        {
            if (meter == null || tick == null)
                return;

            if (!Settings.ShowHungerTicks || foodPool <= 0f)
            {
                tick.Visible = false;
                return;
            }

            var frac = Math.Clamp(foodPool / 1000f, 0f, 1f);
            var span = Math.Max(0, meter.AuthoredWidth - tick.AuthoredWidth);
            tick.AuthoredX = (int)MathF.Floor(span * frac);
            tick.AuthoredY = 0;
            tick.Visible = true;
        }

        private static void DrawFallbackHungerTick(UiElement meter, UiElement tick, float foodPool, UiDrawList list, UiRect clip)
        {
            if (meter == null || !meter.Visible || foodPool <= 0f || tick != null)
                return;

            var frac = Math.Clamp(foodPool / 1000f, 0f, 1f);
            var x = meter.Bounds.X + (int)MathF.Floor(Math.Max(0, meter.Bounds.Width - 2) * frac);
            list.AddSolid(new UiRect(x, meter.Bounds.Y, 2, meter.Bounds.Height), new UiColor(255, 225, 110, 235), clip);
        }
    }
}
