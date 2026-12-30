using System;
using System.Collections.Generic;
using System.Linq;

using ACE.Common;
using ACE.Database;
using ACE.Database.Models.World;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;
using ACE.Server.CreatureGeneration;
using ACE.Server.Entity;
using ACE.Server.Network;
using ACE.Server.WorldObjects;

using Weenie = ACE.Entity.Models.Weenie;

namespace ACE.Server.Command.Handlers
{
    public static class CreatureGenerationCommands
    {
        [CommandHandler("gencreature", AccessLevel.Developer, CommandHandlerFlag.RequiresWorld, 2,
            "CustomDM: Makes a creature at a level and spawns it in front of you.",
            "<creature type, wcid or class name> <level> [melee|caster] [small|standard|large]\n" +
            "A creature type (Drudge, Olthoi...) takes the weenie of that type whose own level fits best.\n" +
            "melee, caster: how it fights (default: as its weenie does where it spawns)\n" +
            "small, standard, large: makes it a group creature, with 3, 6 or 12 times the health")]
        public static void HandleGenCreature(Session session, params string[] parameters)
        {
            if (ConfigManager.Config.Server.WorldRuleset != Ruleset.CustomDM)
            {
                CommandHandlerHelper.WriteOutputInfo(session, "Creature generation is CustomDM only.");
                return;
            }

            if (!int.TryParse(parameters[1], out var level) || level < 1 || level > CreatureFamily.MaxLevel)
            {
                CommandHandlerHelper.WriteOutputInfo(session, $"The level must be a number from 1 to {CreatureFamily.MaxLevel}.");
                return;
            }

            string archetype = null, group = null;
            foreach (var option in parameters.Skip(2).Select(p => p.ToLowerInvariant()))
            {
                if (option is "melee" or "caster")
                    archetype = option;
                else if (FamilyStage.GroupSizes.ContainsKey(option))
                    group = option;
                else
                {
                    CommandHandlerHelper.WriteOutputInfo(session, $"Unknown option {option}: melee, caster, {string.Join(", ", FamilyStage.GroupSizes.Keys)}.");
                    return;
                }
            }

            Weenie weenie;
            if (!uint.TryParse(parameters[0], out _) && Enum.TryParse<CreatureType>(parameters[0], true, out var type))
            {
                weenie = FindWeenie(type, level, archetype);
                if (weenie == null)
                {
                    CommandHandlerHelper.WriteOutputInfo(session, $"There is no {(archetype == null ? "" : archetype + " ")}{type} to make one from.");
                    return;
                }
            }
            else
            {
                weenie = AdminCommands.GetWeenieForCreate(session, parameters[0]);
                if (weenie == null)
                    return;
            }

            var caster = archetype == null ? CreatureGenerationManager.IsCaster(weenie) : archetype == "caster";
            var creature = weenie.WeenieType is WeenieType.Creature or WeenieType.Cow
                ? CreatureGenerationManager.Create(weenie.WeenieClassId, level, caster, group == null ? 1 : FamilyStage.GroupSizes[group]) as Creature : null;
            if (creature == null)
            {
                CommandHandlerHelper.WriteOutputInfo(session, $"{weenie.ClassName} ({weenie.WeenieClassId}) could not be made at level {level}.");
                return;
            }

            creature.Location = session.Player.Location.InFrontOf(5f, true);
            creature.Location.LandblockId = new LandblockId(creature.Location.GetCell());

            if (!creature.EnterWorld())
            {
                CommandHandlerHelper.WriteOutputInfo(session, $"{creature.Name} could not be placed here.");
                creature.Destroy();
                return;
            }

            var traits = CreatureGenerationManager.Traits.GetValueOrDefault(creature.CreatureType ?? CreatureType.Invalid) ?? new CreatureTraits();
            CommandHandlerHelper.WriteOutputInfo(session, $"{creature.Name} ({weenie.WeenieClassId}), level {creature.Level}{(caster ? " caster" : "")}: health {creature.Health.MaxValue}, attack {creature.GetEffectiveAttackSkill()}, " +
                $"defense {creature.GetEffectiveDefenseSkill(CombatType.Melee, false)} melee, {creature.GetEffectiveDefenseSkill(CombatType.Missile, false)} missile, {creature.GetEffectiveMagicDefense()} magic; {creature.XpOverride} XP. " +
                $"Traits of {creature.CreatureType}: toughness {traits.Toughness}, {traits.Defense}, {traits.Tempo}.");
        }

        /// <summary>
        /// The hostile weenie of a type whose authored level is the nearest once brought to the scale of 1-100, any of them when several are as near
        /// </summary>
        private static Weenie FindWeenie(CreatureType type, int level, string archetype)
        {
            using var context = new WorldDbContext();
            var levels = (from t in context.WeeniePropertiesInt
                          join l in context.WeeniePropertiesInt on t.ObjectId equals l.ObjectId
                          where t.Type == (ushort)PropertyInt.CreatureType && t.Value == (int)type && l.Type == (ushort)PropertyInt.Level
                          select new { t.ObjectId, Level = l.Value }).ToList();

            // authored levels go to 240: up to 50 they stay, 126 becomes 90 and 240 becomes 120
            static double Scale(int authored) => authored <= 50 ? authored : authored <= 126 ? 50 + (authored - 50) * 40 / 76.0 : 90 + (authored - 126) * 30 / 114.0;

            foreach (var near in levels.GroupBy(l => Math.Abs(Scale(l.Level) - level)).OrderBy(g => g.Key))
            {
                var fitting = near.Select(l => DatabaseManager.World.GetCachedWeenie(l.ObjectId)).Where(w => w != null && CreatureGenerationManager.IsHostile(w)
                    && w.GetProperty(PropertyBool.LevelGenerationExcluded) != true && (archetype == null || CreatureGenerationManager.IsCaster(w) == (archetype == "caster"))).ToList();
                if (fitting.Count > 0)
                    return fitting[ThreadSafeRandom.Next(0, fitting.Count - 1)];
            }

            return null;
        }
    }
}
