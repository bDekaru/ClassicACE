using System.Linq;

using ACE.Entity.Enum;
using ACE.Server.Managers;
using ACE.Server.Network;

namespace ACE.Server.Command.Handlers
{
    public static class TestCheckpointCommands
    {
        [CommandHandler("checkpoint", AccessLevel.Developer, CommandHandlerFlag.RequiresWorld, 1,
            "Test servers only (EnableTestCommands in Config.js): saves your character and puts it back. Server settings: @testsettings.",
            "save [name] | restore [name] | list | delete <name> | autorestore <name|off>\n" +
            "save: stores your attributes, skills, vitals, spells, enchantments, position, inventory, equipment, character options and quests (name: default \"default\")\n" +
            "restore: logs you out, puts the checkpoint back, and leaves you at character select to log in again\n" +
            "list: your checkpoints, and the characters restored at every logout\n" +
            "delete: removes one of your checkpoints\n" +
            "autorestore: puts your character back to the checkpoint at every logout and at server start; off stops it")]
        public static void HandleCheckpoint(Session session, params string[] parameters)
        {
            if (!TestCheckpointManager.Enabled)
            {
                CommandHandlerHelper.WriteOutputInfo(session, "Test commands are off: set EnableTestCommands to true in Config.js.");
                return;
            }

            var characterId = session.Player.Guid.Full;
            // the files are named after the checkpoints, and Windows file names ignore case
            var name = parameters.Length > 1 ? parameters[1].ToLowerInvariant() : TestCheckpointManager.DefaultName;

            if (!TestCheckpointManager.IsValidName(name))
            {
                CommandHandlerHelper.WriteOutputInfo(session, "A checkpoint name has only letters, digits, - and _.");
                return;
            }

            var subcommand = parameters[0].ToLowerInvariant();

            if ((subcommand == "delete" || subcommand == "autorestore") && parameters.Length < 2)
            {
                CommandHandlerHelper.WriteOutputInfo(session, $"Usage: @checkpoint {subcommand} <name{(subcommand == "autorestore" ? "|off" : "")}>");
                return;
            }

            if ((subcommand == "restore" || subcommand == "delete" || (subcommand == "autorestore" && name != "off")) && !TestCheckpointManager.Exists(characterId, name))
            {
                CommandHandlerHelper.WriteOutputInfo(session, $"You have no checkpoint {name}.");
                return;
            }

            switch (subcommand)
            {
                case "save":
                    TestCheckpointManager.Save(session.Player, name, saved =>
                        CommandHandlerHelper.WriteOutputInfo(session, saved ? $"Checkpoint {name} saved." : $"Checkpoint {name} was NOT saved: see the server log."));
                    break;

                case "restore":
                    CommandHandlerHelper.WriteOutputInfo(session, $"Logging out to restore checkpoint {name}.");
                    TestCheckpointManager.RequestRestore(session.Player, name);
                    break;

                case "list":
                    var names = TestCheckpointManager.GetNames(characterId);
                    var others = TestCheckpointManager.GetAutoRestoreCharacters().Where(c => c.characterId != characterId)
                        .Select(c => $"{PlayerManager.FindByGuid(c.characterId)?.Name ?? $"0x{c.characterId:X8}"} ({c.name})").ToList();

                    CommandHandlerHelper.WriteOutputInfo(session,
                        $"Your checkpoints: {(names.Count > 0 ? string.Join(", ", names) : "none")}\n" +
                        $"Your autorestore: {TestCheckpointManager.GetAutoRestore(characterId) ?? "off"}\n" +
                        $"Other characters with autorestore: {(others.Count > 0 ? string.Join(", ", others) : "none")}");
                    break;

                case "delete":
                    TestCheckpointManager.Delete(characterId, name);

                    if (TestCheckpointManager.GetAutoRestore(characterId) == name)
                    {
                        TestCheckpointManager.SetAutoRestore(characterId, null);
                        CommandHandlerHelper.WriteOutputInfo(session, $"Checkpoint {name} deleted, and autorestore turned off.");
                    }
                    else
                        CommandHandlerHelper.WriteOutputInfo(session, $"Checkpoint {name} deleted.");
                    break;

                case "autorestore":
                    TestCheckpointManager.SetAutoRestore(characterId, name == "off" ? null : name);
                    CommandHandlerHelper.WriteOutputInfo(session, name == "off" ? "Autorestore is off." : $"You go back to checkpoint {name} at every logout and server start.");
                    break;

                default:
                    CommandHandlerHelper.WriteOutputInfo(session, "Usage: @checkpoint save [name] | restore [name] | list | delete <name> | autorestore <name|off>");
                    break;
            }
        }

        [CommandHandler("testsettings", AccessLevel.Developer, CommandHandlerFlag.None, 1,
            "Test servers only (EnableTestCommands in Config.js): backs up the server settings for a test series and puts them back after it.",
            "start | end | status\n" +
            "start: backs up the bool, long and double settings; change them with @modifybool, @modifylong and @modifydouble\n" +
            "end: puts back every setting that differs from the backup and ends the session\n" +
            "status: whether a session is open, and the settings that differ from its backup\n" +
            "A session stays open across server restarts until it is ended.")]
        public static void HandleTestSettings(Session session, params string[] parameters)
        {
            if (!TestCheckpointManager.Enabled)
            {
                CommandHandlerHelper.WriteOutputInfo(session, "Test commands are off: set EnableTestCommands to true in Config.js.");
                return;
            }

            var subcommand = parameters[0].ToLowerInvariant();
            var started = TestCheckpointManager.GetTestSettingsStart();

            if ((subcommand == "end" || subcommand == "status") && started == null)
            {
                CommandHandlerHelper.WriteOutputInfo(session, "No test settings session is open.");
                return;
            }

            switch (subcommand)
            {
                case "start":
                    CommandHandlerHelper.WriteOutputInfo(session, TestCheckpointManager.StartTestSettings()
                        ? "Test settings session started: the server settings are backed up."
                        : $"A test settings session is already open since {started:u}: end it first.");
                    break;

                case "end":
                case "status":
                    var changed = TestCheckpointManager.CompareTestSettings(subcommand == "end");
                    var list = changed.Count > 0 ? string.Join("\n", changed) : "none";

                    CommandHandlerHelper.WriteOutputInfo(session, subcommand == "end"
                        ? $"Test settings session ended, settings put back:\n{list}"
                        : $"Test settings session open since {started:u}, settings changed since:\n{list}");
                    break;

                default:
                    CommandHandlerHelper.WriteOutputInfo(session, "Usage: @testsettings start | end | status");
                    break;
            }
        }
    }
}
