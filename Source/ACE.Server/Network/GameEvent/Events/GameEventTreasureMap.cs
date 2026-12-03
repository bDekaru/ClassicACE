using System.Text;

using ACE.Server.WorldObjects;

namespace ACE.Server.Network.GameEvent.Events
{
    /// <summary>
    /// The treasure tab of the map window, for the patched CustomDM client. No view empties the tab.
    /// </summary>
    public class GameEventTreasureMap : GameEventMessage
    {
        public GameEventTreasureMap(Session session, TreasureMapView view)
            : base(GameEventType.TreasureMap, GameMessageGroup.UIQueue, session)
        {
            Writer.Write(view != null ? 1 : 0);

            if (view == null)
                return;

            foreach (var tile in view.Tiles)
                Writer.Write(tile);

            Writer.Write(view.TilesX);
            Writer.Write(view.TilesY);
            Writer.Write(view.MarkX);
            Writer.Write(view.MarkY);
            Writer.Write(Encoding.Unicode.GetBytes(view.Name + '\0')); // the client takes it as it is, as a wide string
            Writer.Align();
        }
    }
}
