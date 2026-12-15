using ACE.Common;
using ACE.Server.Network.Structure;
using ACE.Server.Physics;

namespace ACE.Server.Network.GameAction.Actions
{
    public static class GameActionJump
    {
        [GameAction(GameActionType.Jump)]
        public static void Handle(ClientMessage message, Session session)
        {
            var jumpPack = new JumpPack(message.Payload);

            var stamps = new MovementStamps(
                jumpPack.InstanceSequence,
                jumpPack.TeleportSequence,
                jumpPack.ForcePositionSequence);

            if (!PlayerMovementValidator.ArePositionStampsCurrent(stamps, PlayerMovementValidator.GetServerStamps(session.Player)))
                return;

            if (!PlayerMovementValidator.IsFinitePosition(jumpPack.Position))
                return;

            if (!session.Player.Teleporting)
                session.Player.MovementValidator.EnqueueSample(jumpPack.Position, Time.GetUnixTime(), false, true);

            session.Player.HandleActionJump(jumpPack);

            if (session.Player.IsPlayerMovingTo)
                session.Player.StopExistingMoveToChains();

            if (session.Player.IsPlayerMovingTo2)
                session.Player.StopExistingMoveToChains2();
        }
    }
}
