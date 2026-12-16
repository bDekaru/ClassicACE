
using Microsoft.Extensions.Logging;

using ACE.Common;
using ACE.Common.Extensions;
using ACE.Database;
using ACE.Database.Models.World;
using ACE.Entity.Enum;
using ACE.Server.Entity;
using ACE.Server.Entity.Actions;
using ACE.Server.Factories;
using ACE.Server.Factories.Enum;
using ACE.Server.Managers;
using ACE.Server.Network.GameMessages.Messages;
using ACE.Server.Pathfinding;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ACE.Server.WorldObjects
{
    partial class Player
    {
        public void HandleActionAbandonContract(uint contractId)
        {
            ContractManager.Abandon(contractId);
        }

        /// <summary>
        /// Metres added to a site's travel distance before weighting it, so that very close sites don't take every draw.
        /// </summary>
        private const float ExplorationDistanceSoftening = 500;

        /// <summary>
        /// Gives the assignments being prepared, with the travel distances to their sites if known.
        /// </summary>
        private Action<Dictionary<int, float>> pendingExplorationAssignment;

        public void RefreshExplorationAssignments(WorldObject sourceObject = null, bool confirmed = false, bool fromAcademy = false)
        {
            if (Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return;

            if (pendingExplorationAssignment != null)
            {
                if (sourceObject != null)
                    GiveFromEmote(sourceObject, (uint)Factories.Enum.WeenieClassName.blankExplorationContract); // Return Blank Contract.
                return;
            }

            var hasAssignments = Exploration1LandblockId != 0 || Exploration2LandblockId != 0 || Exploration3LandblockId != 0;
            if (!fromAcademy && !confirmed && hasAssignments)
            {
                if (sourceObject != null)
                {
                    if (!ConfirmationManager.EnqueueSend(new Confirmation_Custom(Guid, () => RefreshExplorationAssignments(sourceObject, true), () => GiveFromEmote(sourceObject, (uint)Factories.Enum.WeenieClassName.blankExplorationContract)), "This will overwrite all current exploration assignments.\nProceed?"))
                    {
                        GiveFromEmote(sourceObject, (uint)Factories.Enum.WeenieClassName.blankExplorationContract);
                        SendWeenieError(WeenieError.ConfirmationInProgress);
                    }
                }
                else
                {
                    if (!ConfirmationManager.EnqueueSend(new Confirmation_Custom(Guid, () => RefreshExplorationAssignments(sourceObject, true)), "This will overwrite all current exploration assignments.\nProceed?"))
                        SendWeenieError(WeenieError.ConfirmationInProgress);
                }
                return;
            }

            var level = Level ?? 1;
            var minLevel = Math.Max(level - (int)Math.Ceiling(level * 0.1f), 1);
            var maxLevel = level + (int)Math.Ceiling(level * 0.2f);
            if (level >= 100)
                maxLevel = int.MaxValue;
            var explorationList = DatabaseManager.World.GetExplorationSitesByLevelRange(minLevel, maxLevel, level);

            // the distance search is too slow for the world thread
            // the academy's exit is quest restricted, which the distance search doesn't take: measure from where it leads
            var exit = fromAcademy ? CurrentLandblock?.GetWorldObjectsForPhysicsHandling().OfType<Portal>().FirstOrDefault()?.Destination : null;
            var start = new ACE.Entity.Position(exit ?? Location);
            pendingExplorationAssignment = distances => AssignExplorationSites(explorationList, distances, sourceObject, fromAcademy);
            var sites = explorationList.Select(c => c.Landblock).ToList();
            Task.Run(() =>
            {
                Dictionary<int, float> distances = null;
                try
                {
                    distances = Pathfinder.GetTravelDistances(start, level, sites);
                }
                catch (Exception e)
                {
                    log.LogError($"Exploration assignments: finding the travel distances for {Name} failed: {e}");
                }

                WorldManager.EnqueueAction(new ActionEventDelegate(() => FinishExplorationAssignment(distances)));
            });
        }

        /// <summary>
        /// Does nothing if no assignment is pending: logging out finishes it early, without distances.
        /// </summary>
        private void FinishExplorationAssignment(Dictionary<int, float> distances = null)
        {
            var assign = pendingExplorationAssignment;
            pendingExplorationAssignment = null;
            assign?.Invoke(distances);
        }

        private void AssignExplorationSites(List<ExplorationSite> explorationList, Dictionary<int, float> distances, WorldObject sourceObject, bool fromAcademy)
        {
            bool useName = sourceObject?.Name.Length > 0;
            var msg = $"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}Unfortunately there's no available exploration assignments suited for you at the moment.{(useName ? $"\"" : "")}";

            if (useName)
            {
                // Cleanup extra contracts that might have cropped up.
                TryConsumeFromEquippedObjectsWithNetworking((uint)Factories.Enum.WeenieClassName.explorationContract);
                TryConsumeFromInventoryWithNetworking((uint)Factories.Enum.WeenieClassName.explorationContract);
            }

            if (explorationList.Count == 0)
            {
                if(!fromAcademy)
                    Session.Network.EnqueueSend(new GameMessageSystemChat(msg, useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));

                if (sourceObject != null)
                    GiveFromEmote(sourceObject, (uint)Factories.Enum.WeenieClassName.blankExplorationContract); // Return Blank Contract.

                Exploration1LandblockId = 0;
                Exploration1KillProgressTracker = 0;
                Exploration1MarkerProgressTracker = 0;
                Exploration1Description = "";
                Exploration1LandblockReached = false;

                Exploration2LandblockId = 0;
                Exploration2KillProgressTracker = 0;
                Exploration2MarkerProgressTracker = 0;
                Exploration2Description = "";
                Exploration2LandblockReached = false;

                Exploration3LandblockId = 0;
                Exploration3KillProgressTracker = 0;
                Exploration3MarkerProgressTracker = 0;
                Exploration3Description = "";
                Exploration3LandblockReached = false;
                return;
            }

            // Sites never given come first, then the ones given longest ago. Ties are drawn at random, closer sites more
            // likely; one with no known way there counts as the farthest. The sort is stable, so without distances ties stay
            // shuffled.
            var farthest = distances?.Values.Where(d => d != float.MaxValue).DefaultIfEmpty(0).Max() ?? 0;
            double DrawKey(int landblock)
            {
                if (distances == null)
                    return 0;

                // exponential variate over the weight: the smallest of these is a weighted draw
                var distance = Math.Min(distances.GetValueOrDefault(landblock, float.MaxValue), farthest);
                return -Math.Log(1.0 - ThreadSafeRandom.Next(0.0f, 1.0f)) * Math.Pow(distance + ExplorationDistanceSoftening, 2);
            }

            var timesGiven = QuestManager.GetQuests().ToDictionary(q => q.QuestName, q => q.LastTimeCompleted, StringComparer.OrdinalIgnoreCase);
            explorationList.Shuffle();
            explorationList = explorationList.OrderBy(c => timesGiven.GetValueOrDefault(GetExplorationSiteQuestName(c.Landblock))).ThenBy(c => DrawKey(c.Landblock)).ToList();

            var entry = explorationList[0];
            explorationList.RemoveAt(0);
            QuestManager.Stamp(GetExplorationSiteQuestName(entry.Landblock));

            var modifiedCreatureCount = Math.Clamp(entry.CreatureCount, 10, 50);
            var explorationKillAmount = (int)ThreadSafeRandom.Next(modifiedCreatureCount, modifiedCreatureCount * 2.0f);
            var explorationMarkerAmount = Math.Clamp(1 + (int)Math.Floor(explorationKillAmount / 20f), 1, 5);

            Exploration1LandblockId = entry.Landblock;
            Exploration1KillProgressTracker = explorationKillAmount;
            Exploration1MarkerProgressTracker = explorationMarkerAmount;
            Exploration1LandblockReached = false;

            string entryName;
            string entryDirections;
            var entryLandblock = DatabaseManager.World.GetLandblockDescriptionsByLandblock((ushort)entry.Landblock).FirstOrDefault();
            if (entryLandblock != null)
            {
                entryName = entryLandblock.Name;
                if (entryLandblock.MicroRegion != "")
                    entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference} in {entryLandblock.MicroRegion}";
                else if (entryLandblock.MacroRegion != "" && entryLandblock.MacroRegion != "Dereth")
                    entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference} in {entryLandblock.MacroRegion}";
                else
                    entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference}";
            }
            else
            {
                entryName = $"unknown location({entry.Landblock})";
                entryDirections = "at an unknown location";
            }

            Exploration1Description = $"Explore {entryName} by killing {explorationKillAmount:N0} {entry.ContentDescription} and finding {explorationMarkerAmount:N0} exploration marker{(explorationMarkerAmount > 1 ? "s" : "")}. It is located {entryDirections}.";
            msg = $"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}{Exploration1Description}{(useName ? $"\"" : "")}";

            if (useName && !fromAcademy)
                Session.Network.EnqueueSend(new GameMessageSystemChat($"{sourceObject.Name} tells you, \"Here's your assignments:\"", ChatMessageType.Tell));
            Session.Network.EnqueueSend(new GameMessageSystemChat(msg, useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));

            if (explorationList.Count != 0 && !fromAcademy)
            {
                entry = explorationList[0];
                explorationList.RemoveAt(0);
                QuestManager.Stamp(GetExplorationSiteQuestName(entry.Landblock));
                modifiedCreatureCount = Math.Clamp(entry.CreatureCount, 10, 50);
                explorationKillAmount = (int)ThreadSafeRandom.Next(modifiedCreatureCount, modifiedCreatureCount * 2.0f);
                explorationMarkerAmount = Math.Clamp(1 + (int)Math.Floor(explorationKillAmount / 20f), 1, 5);

                Exploration2LandblockId = entry.Landblock;
                Exploration2KillProgressTracker = explorationKillAmount;
                Exploration2MarkerProgressTracker = explorationMarkerAmount;
                Exploration2LandblockReached = false;

                entryLandblock = DatabaseManager.World.GetLandblockDescriptionsByLandblock((ushort)entry.Landblock).FirstOrDefault();
                if (entryLandblock != null)
                {
                    entryName = entryLandblock.Name;
                    if (entryLandblock.MicroRegion != "")
                        entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference} in {entryLandblock.MicroRegion}";
                    else if (entryLandblock.MacroRegion != "" && entryLandblock.MacroRegion != "Dereth")
                        entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference} in {entryLandblock.MacroRegion}";
                    else
                        entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference}";
                }
                else
                {
                    entryName = $"unknown location({entry.Landblock})";
                    entryDirections = "at an unknown location";
                }

                Exploration2Description = $"Explore {entryName} by killing {explorationKillAmount:N0} {entry.ContentDescription} and finding {explorationMarkerAmount:N0} exploration marker{(explorationMarkerAmount > 1 ? "s" : "")}. It is located {entryDirections}.";
                msg = $"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}{Exploration2Description}{(useName ? $"\"" : "")}";

                Session.Network.EnqueueSend(new GameMessageSystemChat(msg, useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));
            }
            else
            {
                Exploration2LandblockId = 0;
                Exploration2KillProgressTracker = 0;
                Exploration2MarkerProgressTracker = 0;
                Exploration2Description = "";
                Exploration2LandblockReached = false;
            }

            if (explorationList.Count != 0 && !fromAcademy)
            {
                entry = explorationList[0];
                explorationList.RemoveAt(0);
                QuestManager.Stamp(GetExplorationSiteQuestName(entry.Landblock));
                modifiedCreatureCount = Math.Clamp(entry.CreatureCount, 10, 50);
                explorationKillAmount = (int)ThreadSafeRandom.Next(modifiedCreatureCount, modifiedCreatureCount * 2.0f);
                explorationMarkerAmount = Math.Clamp(1 + (int)Math.Floor(explorationKillAmount / 20f), 1, 5);

                Exploration3LandblockId = entry.Landblock;
                Exploration3KillProgressTracker = explorationKillAmount;
                Exploration3MarkerProgressTracker = explorationMarkerAmount;
                Exploration3LandblockReached = false;

                entryLandblock = DatabaseManager.World.GetLandblockDescriptionsByLandblock((ushort)entry.Landblock).FirstOrDefault();
                if (entryLandblock != null)
                {
                    entryName = entryLandblock.Name;
                    if (entryLandblock.MicroRegion != "")
                        entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference} in {entryLandblock.MicroRegion}";
                    else if (entryLandblock.MacroRegion != "" && entryLandblock.MacroRegion != "Dereth")
                        entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference} in {entryLandblock.MacroRegion}";
                    else
                        entryDirections = $"{entryLandblock.Directions} {entryLandblock.Reference}";
                }
                else
                {
                    entryName = $"unknown location({entry.Landblock})";
                    entryDirections = "at an unknown location";
                }

                Exploration3Description = $"Explore {entryName} by killing {explorationKillAmount:N0} {entry.ContentDescription} and finding {explorationMarkerAmount:N0} exploration marker{(explorationMarkerAmount > 1 ? "s" : "")}. It is located {entryDirections}.";
                msg = $"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}{Exploration3Description}{(useName ? $"\"" : "")}";

                Session.Network.EnqueueSend(new GameMessageSystemChat(msg, useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));
            }
            else
            {
                Exploration3LandblockId = 0;
                Exploration3KillProgressTracker = 0;
                Exploration3MarkerProgressTracker = 0;
                Exploration3Description = "";
                Exploration3LandblockReached = false;
            }

            if (sourceObject != null)
            {
                if(!fromAcademy)
                    QuestManager.Stamp("ExplorationAssignmentsGiven");
                GiveFromEmote(sourceObject, (uint)Factories.Enum.WeenieClassName.explorationContract); // Give new contract.
            }
        }

        private static string GetExplorationSiteQuestName(int landblock) => $"ExplorationSite_{landblock:X4}";

        public static int CalculateExplorationScripReward(int creatureCount, int randomBonus)
        {
            var clampedCount = Math.Clamp(creatureCount, 10, 50);
            return 2 + (int)Math.Round(clampedCount / 12.5) + randomBonus;
        }

        private static int RollExplorationScripReward(int landblockId)
        {
            var site = DatabaseManager.World.GetExplorationSitesByLandblock((ushort)landblockId).FirstOrDefault();
            return CalculateExplorationScripReward(site?.CreatureCount ?? 25, ThreadSafeRandom.Next(0, 1));
        }

        public void RewardExplorationAssignments(WorldObject sourceObject = null, bool confirmed = false)
        {
            bool useName = sourceObject?.Name.Length > 0;

            var hasAssignment1 = false;
            var hasAssignment2 = false;
            var hasAssignment3 = false;
            var assignment1Complete = false;
            var assignment2Complete = false;
            var assignment3Complete = false;

            if (Exploration1LandblockId != 0 && Exploration1Description.Length > 0)
            {
                hasAssignment1 = true;
                assignment1Complete = Exploration1LandblockReached && Exploration1KillProgressTracker <= 0 && Exploration1MarkerProgressTracker <= 0;
            }
            if (Exploration2LandblockId != 0 && Exploration2Description.Length > 0)
            {
                hasAssignment2 = true;
                assignment2Complete = Exploration2LandblockReached && Exploration2KillProgressTracker <= 0 && Exploration2MarkerProgressTracker <= 0;
            }
            if (Exploration3LandblockId != 0 && Exploration3Description.Length > 0)
            {
                hasAssignment3 = true;
                assignment3Complete = Exploration3LandblockReached && Exploration3KillProgressTracker <= 0 && Exploration3MarkerProgressTracker <= 0;
            }

            if (useName)
            {
                // Cleanup extra contracts that might have cropped up.
                TryConsumeFromEquippedObjectsWithNetworking((uint)Factories.Enum.WeenieClassName.explorationContract);
                TryConsumeFromInventoryWithNetworking((uint)Factories.Enum.WeenieClassName.explorationContract);
            }

            if (!hasAssignment1 && !hasAssignment2 && !hasAssignment3)
                Session.Network.EnqueueSend(new GameMessageSystemChat($"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}{"You have no assignments!"}{(useName ? $"\"" : "")}", useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));
            else if (!assignment1Complete && !assignment2Complete && !assignment3Complete)
                Session.Network.EnqueueSend(new GameMessageSystemChat($"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}{"None of your assignments are complete!"}{(useName ? $"\"" : "")}", useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));
            else
            {
                Session.Network.EnqueueSend(new GameMessageSystemChat($"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}Here's your reward for the completed assignments:{(useName ? "\"" : "")}", useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));

                var rewardAmount = 0;

                if (assignment1Complete)
                {
                    rewardAmount += RollExplorationScripReward(Exploration1LandblockId);

                    Exploration1LandblockId = 0;
                    Exploration1KillProgressTracker = 0;
                    Exploration1MarkerProgressTracker = 0;
                    Exploration1Description = "";
                    Exploration1LandblockReached = false;
                }
                if (assignment2Complete)
                {
                    rewardAmount += RollExplorationScripReward(Exploration2LandblockId);

                    Exploration2LandblockId = 0;
                    Exploration2KillProgressTracker = 0;
                    Exploration2MarkerProgressTracker = 0;
                    Exploration2Description = "";
                    Exploration2LandblockReached = false;
                }
                if (assignment3Complete)
                {
                    rewardAmount += RollExplorationScripReward(Exploration3LandblockId);

                    Exploration3LandblockId = 0;
                    Exploration3KillProgressTracker = 0;
                    Exploration3MarkerProgressTracker = 0;
                    Exploration3Description = "";
                    Exploration3LandblockReached = false;
                }

                GiveFromEmote(sourceObject, (uint)Factories.Enum.WeenieClassName.explorationScrip, rewardAmount);
                Session.Network.EnqueueSend(new GameMessageSystemChat($"{(useName ? $"{sourceObject.Name} tells you, \"" : "")}Look for the Exploration Society Quartermasters, they will trade salvage for your scrip.{(useName ? "\"" : "")}", useName ? ChatMessageType.Tell : ChatMessageType.Broadcast));
            }

            if (sourceObject != null && ((hasAssignment1 && !assignment1Complete) || (hasAssignment2 && !assignment2Complete) || (hasAssignment3 && !assignment3Complete)))
            {
                GiveFromEmote(sourceObject, (uint)Factories.Enum.WeenieClassName.explorationContract); // Return contract if there's still unfinished contracts.
            }
        }

        private string GetCurrentLandblockName()
        {
            var landblockDescription = DatabaseManager.World.GetLandblockDescriptionsByLandblock(CurrentLandblock.Id.Landblock).FirstOrDefault();
            if (landblockDescription != null)
                return  landblockDescription.Name;
            else
                return null;
        }

        public void CheckExplorationLandblock(Landblock landblock)
        {
            if (landblock == null || Common.ConfigManager.Config.Server.WorldRuleset != Common.Ruleset.CustomDM)
                return;

            var landblockId = landblock.Id.Raw >> 16;
            if (!Exploration1LandblockReached && Exploration1LandblockId != 0 && Exploration1LandblockId == landblockId)
            {
                Exploration1LandblockReached = true;
                var msg = $"You've reached {GetCurrentLandblockName() ?? "your exploration contract's location"}! {Exploration1KillProgressTracker:N0} kill{(Exploration1KillProgressTracker != 1 ? "s" : "")} remaining and {Exploration1MarkerProgressTracker:N0} marker{(Exploration1MarkerProgressTracker != 1 ? "s" : "")} remaining.";

                var explorationSite = DatabaseManager.World.GetExplorationSitesByLandblock((ushort)landblockId).FirstOrDefault();
                var level = explorationSite != null ? Math.Min(explorationSite.Level, Level ?? 1) : Level;
                EarnXP((-level ?? -1) - 1000, XpType.Exploration, null, null, 0, null, ShareType.Fellowship, msg, (PropertyManager.GetDouble("exploration_bonus_xp").Item + 0.5) * 3);
                PlayParticleEffect(PlayScript.AugmentationUseAttribute, Guid);
                if (Exploration1KillProgressTracker == 0 && Exploration1MarkerProgressTracker == 0)
                    Session.Network.EnqueueSend(new GameMessageSystemChat("Your exploration assignment is now fulfilled!", ChatMessageType.Broadcast));
            }

            if (!Exploration2LandblockReached && Exploration2LandblockId != 0 && Exploration2LandblockId == landblockId)
            {
                Exploration2LandblockReached = true;
                var msg = $"You've reached {GetCurrentLandblockName() ?? "your exploration contract's location"}! {Exploration2KillProgressTracker:N0} kill{(Exploration2KillProgressTracker != 1 ? "s" : "")} remaining and {Exploration2MarkerProgressTracker:N0} marker{(Exploration2MarkerProgressTracker != 1 ? "s" : "")} remaining.";

                var explorationSite = DatabaseManager.World.GetExplorationSitesByLandblock((ushort)landblockId).FirstOrDefault();
                var level = explorationSite != null ? Math.Min(explorationSite.Level, Level ?? 1) : Level;
                EarnXP((-level ?? -1) - 1000, XpType.Exploration, null, null, 0, null, ShareType.Fellowship, msg, (PropertyManager.GetDouble("exploration_bonus_xp").Item + 0.5) * 3);
                PlayParticleEffect(PlayScript.AugmentationUseAttribute, Guid);
                if (Exploration2KillProgressTracker == 0 && Exploration2MarkerProgressTracker == 0)
                    Session.Network.EnqueueSend(new GameMessageSystemChat("Your exploration assignment is now fulfilled!", ChatMessageType.Broadcast));
            }

            if (!Exploration3LandblockReached && Exploration3LandblockId != 0 && Exploration3LandblockId == landblockId)
            {
                Exploration3LandblockReached = true;
                var msg = $"You've reached {GetCurrentLandblockName() ?? "your exploration contract's location"}! {Exploration3KillProgressTracker:N0} kill{(Exploration3KillProgressTracker != 1 ? "s" : "")} remaining and {Exploration3MarkerProgressTracker:N0} marker{(Exploration3MarkerProgressTracker != 1 ? "s" : "")} remaining.";

                var explorationSite = DatabaseManager.World.GetExplorationSitesByLandblock((ushort)landblockId).FirstOrDefault();
                var level = explorationSite != null ? Math.Min(explorationSite.Level, Level ?? 1) : Level;
                EarnXP((-level ?? -1) - 1000, XpType.Exploration, null, null, 0, null, ShareType.Fellowship, msg, (PropertyManager.GetDouble("exploration_bonus_xp").Item + 0.5) * 3);
                PlayParticleEffect(PlayScript.AugmentationUseAttribute, Guid);
                if (Exploration3KillProgressTracker == 0 && Exploration3MarkerProgressTracker == 0)
                    Session.Network.EnqueueSend(new GameMessageSystemChat("Your exploration assignment is now fulfilled!", ChatMessageType.Broadcast));
            }
        }
    }
}
