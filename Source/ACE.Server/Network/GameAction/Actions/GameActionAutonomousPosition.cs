using System;

using ACE.Common;
using ACE.Entity;
using ACE.Server.Managers;
using ACE.Server.Physics;

namespace ACE.Server.Network.GameAction.Actions
{
    public static class GameActionAutonomousPosition
    {
        /// <summary>
        /// Sent every ~1 second by the client when a player is moving,
        /// with the latest position from the client
        /// </summary>
        [GameAction(GameActionType.AutonomousPosition)]
        public static void Handle(ClientMessage message, Session session)
        {
            //Console.WriteLine($"{session.Player.Name}.AutoPos");

            if (session.Player.PKLogout || session.Player.IsDead)
                return;

            var position = new Position(message.Payload);

            var instanceTimestamp = message.Payload.ReadUInt16();
            var serverControlTimestamp = message.Payload.ReadUInt16();
            var teleportTimestamp = message.Payload.ReadUInt16();
            var forcePositionTimestamp = message.Payload.ReadUInt16();
            var contact = message.Payload.ReadByte() != 0;

            message.Payload.Align();

            if (!PlayerMovementValidator.IsFinitePosition(position))
                return;

            var stamps = new MovementStamps(instanceTimestamp, teleportTimestamp, forcePositionTimestamp);
            if (!PlayerMovementValidator.ArePositionStampsCurrent(stamps, PlayerMovementValidator.GetServerStamps(session.Player)))
                return;

            session.Player.LastContact = contact;
            if (contact && !PropertyManager.GetBool("enforce_player_movement").Item)
                session.Player.LastGroundPos = position;

            if (!session.Player.Teleporting)
                session.Player.MovementValidator.EnqueueSample(position, Time.GetUnixTime(), true, contact, isAutonomousPosition: true);
        }
    }
}
