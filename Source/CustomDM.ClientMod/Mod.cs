using System;

using ACE.Entity.Enum.Properties;

using Mag_ACClient.Mods;
using Mag_ACClient.UI;

namespace CustomDM.ClientMod
{
    public sealed class Mod : BasicMod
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
        private static HudController lastHud;

        public Mod() : base("ClassicACE.CustomDM.ClientMod")
        {
        }

        protected override void OnInitialize()
        {
            Settings = LoadSettings<CustomDmSettings>();
            TreasureMap = TreasureMapState.Empty;
            hpFoodPool = 0f;
            stamFoodPool = 0f;
            manaFoodPool = 0f;

            RegisterCommand("customdm", (_, hud, _) =>
            {
                hud?.AddChatMessage($"CustomDM mod active: version={Settings.ClientVersion}, strBonus=+{Settings.EncumbranceStrengthBonus}, runDiv={Settings.RunRateDivisor}, jumpDiv={Settings.JumpHeightDivisor}, v4={Settings.EnableSpellFormulaV4}.");
                return true;
            });

            RegisterCustomGameEvent(TreasureMapState.GameEventId, (payload, hud, _) =>
            {
                if (!Settings.EnableTreasureMapTab)
                    return;

                TreasureMap = TreasureMapState.ParseGameEventPayload(payload);
                TreasureMapState.SyncToHud(hud, TreasureMap, Settings.EnableTreasureMapTab);
            });

            RegisterFrameUpdate((_, _, hud, client) =>
            {
                lastHud = hud;
                if (!Settings.ShowHungerTicks || client?.Character == null)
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
                lastHud = hud;
                if (hud == null)
                    return;

                var root = hud.RootElement;
                if (root != null)
                {
                    SyncHungerTickElement(root.FindById(HpMeterId), hpFoodPool);
                    SyncHungerTickElement(root.FindById(StamMeterId), stamFoodPool);
                    SyncHungerTickElement(root.FindById(ManaMeterId), manaFoodPool);
                }

                if (hud.ShowPanelsDock && hud.ActiveTab == HudPanelTab.Map)
                    TreasureMapState.SyncToHud(hud, TreasureMap, Settings.EnableTreasureMapTab);
            });

            RegisterHudOverlay((list, _, clip) =>
            {
                if (!Settings.ShowHungerTicks || list == null || lastHud?.RootElement == null)
                    return;

                var root = lastHud.RootElement;
                DrawFallbackHungerTick(root.FindById(HpMeterId), hpFoodPool, list, clip);
                DrawFallbackHungerTick(root.FindById(StamMeterId), stamFoodPool, list, clip);
                DrawFallbackHungerTick(root.FindById(ManaMeterId), manaFoodPool, list, clip);
            });
        }

        protected override void OnDispose()
        {
            TreasureMap = TreasureMapState.Empty;
            hpFoodPool = 0f;
            stamFoodPool = 0f;
            manaFoodPool = 0f;
            lastHud = null;
        }

        private static void SyncHungerTickElement(UiElement meter, float foodPool)
        {
            if (meter == null)
                return;

            var tick = meter.FindById(HungerTickElementId);
            if (tick == null)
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

        private static void DrawFallbackHungerTick(UiElement meter, float foodPool, UiDrawList list, UiRect clip)
        {
            if (meter == null || !meter.Visible || foodPool <= 0f || meter.FindById(HungerTickElementId) != null)
                return;

            var frac = Math.Clamp(foodPool / 1000f, 0f, 1f);
            var x = meter.Bounds.X + (int)MathF.Floor(Math.Max(0, meter.Bounds.Width - 2) * frac);
            list.AddSolid(new UiRect(x, meter.Bounds.Y, 2, meter.Bounds.Height), new UiColor(255, 225, 110, 235), clip);
        }
    }
}
