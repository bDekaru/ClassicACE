using System;
using System.IO;
using System.Reflection;

using Microsoft.Extensions.Logging;

using ACE.Common.Logging;
using ACE.Database;
using ACE.Entity.Enum.Properties;
using ACE.Entity.Models;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// Procedural creatures (CustomDM): loads the creature families at start.
    /// </summary>
    public static class CreatureGenerationManager
    {
        private static readonly ILogger log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly string FamilyFolder = Path.Combine(AppContext.BaseDirectory, "CreatureGeneration", "Data", "families");

        /// <summary>
        /// The families in use, replaced whole when loaded, so readers never see a half-loaded set.
        /// </summary>
        public static CreatureFamilySet Families { get; private set; } = new();

        /// <summary>
        /// Never throws: a file or family that fails its checks is logged and left out, so its creatures keep today's data.
        /// </summary>
        public static void Load()
        {
            try
            {
                Families = CreatureFamilySet.Load(FamilyFolder, wcid => DatabaseManager.World.GetCachedWeenie(wcid)?.GetProperty(PropertyString.Name), out var problems);

                foreach (var problem in problems)
                    log.LogError("Creature generation: {Problem}", problem);

                log.LogInformation("Creature generation: {Count} creature families loaded, {Skipped} problems", Families.Families.Count, problems.Count);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Creature generation: loading the creature families failed");
            }
        }
    }
}
