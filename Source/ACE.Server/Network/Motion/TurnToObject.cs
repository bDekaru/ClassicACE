using System.IO;
using ACE.Entity;
using ACE.Server.Entity;

namespace ACE.Server.Network.Structure
{
    public class TurnToObject
    {
        public ObjectGuid Target;
        public float DesiredHeading;               // bearing to the object. The client uses it only when it doesn't know the target
                                                   // object (it then turns to this heading); with the object it turns to the object
                                                   // and uses the DesiredHeading in the TurnToParameters (0)
        public TurnToParameters TurnToParameters;  // set of turning parameters

        public TurnToObject(Motion motion)
        {
            Target = motion.TargetGuid;
            DesiredHeading = motion.DesiredHeading;

            TurnToParameters = new TurnToParameters(motion);
        }
    }

    public static class TurnToObjectExtensions
    {
        public static void Write(this BinaryWriter writer, TurnToObject turnTo)
        {
            writer.WriteGuid(turnTo.Target);
            writer.Write(turnTo.DesiredHeading);
            writer.Write(turnTo.TurnToParameters);
        }
    }
}
