using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Entity.Models;
using ACE.Server.Entity;
using ACE.Server.Network.GameEvent.Events;
using ACE.Server.Network.GameMessages.Messages;

namespace ACE.Server.WorldObjects
{
    public class SpellConduit : WorldObject
    {
        /// <summary>
        /// A new biota be created taking all of its values from weenie.
        /// </summary>
        public SpellConduit(Weenie weenie, ObjectGuid guid) : base(weenie, guid)
        {
            SetEphemeralValues();
        }

        /// <summary>
        /// Restore a WorldObject from the database.
        /// </summary>
        public SpellConduit(Biota biota) : base(biota)
        {
            SetEphemeralValues();
        }

        private void SetEphemeralValues()
        {
            if (SpellDID.HasValue)
            {
                var spell = new Spell(SpellDID.Value);
                if (!spell.NotFound)
                    ApplyCooldown(spell);
            }
        }

        private void ApplyCooldown(Spell spell)
        {
            if (spell.IsMetaspell)
            {
                CooldownId = null;
                CooldownDuration = null;
                return;
            }

            CooldownId = spell.School switch
            {
                MagicSchool.LifeMagic => 223,
                MagicSchool.VoidMagic => 224,
                _ => 222,
            };

            CooldownDuration = spell.Level switch
            {
                1 => 4.0f,
                2 => 5.0f,
                3 => 6.0f,
                4 => 7.0f,
                5 => 8.0f,
                6 => 9.0f,
                7 => 11.0f,
                _ => 13.0f,
            };
        }

        public override void ActOnUse(WorldObject activator)
        {
            if (!(activator is Player player))
                return;

            if (SpellDID.HasValue)
            {
                var spell = new Spell((uint)SpellDID);
                if (spell.IsSelfTargeted)
                    player.HandleActionCastTargetedSpell(player.Guid.Full, spell.Id, this, true);
                else if (spell.NonComponentTargetType == ItemType.None)
                    player.HandleActionMagicCastUnTargetedSpell(spell.Id, this, true);
                else
                {
                    var target = player.GetQueryTarget(Guid.Full);

                    if (target == null)
                        player.SendTransientError("You must select a target for this spell.");
                    else if (target != player)
                        player.HandleActionCastTargetedSpell(target.Guid.Full, spell.Id, this, true);
                    else
                        player.SendTransientError("Cannot cast this spell upon yourself");
                }
                return;
            }
            else if(player.SpellConduitToAttune == null)
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Spell attuning process started: the next valid spell you cast will be attuned to this spell conduit. To cancel this process use the spell conduit again.", ChatMessageType.Magic));
                player.SpellConduitToAttune = this;
            }
            else
            {
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"You cancel the spell attuning process.", ChatMessageType.Magic));
                player.SpellConduitToAttune = null;
            }
        }

        public void AttuneSpell(Player player, Spell spell)
        {
            if (IsDestroyed || SpellDID.HasValue || player.FindObject(Guid.Full, Player.SearchLocations.MyInventory) == null)
            {
                player.SpellConduitToAttune = null;
                return;
            }

            var validLevel = Level ?? 0;
            var spellLevel = spell.Level;
            if (validLevel != 0 && spellLevel != validLevel)
            {
                player.SpellConduitToAttune = null;
                player.Session.Network.EnqueueSend(new GameMessageSystemChat($"Attuning process failed: spell is of the wrong level.", ChatMessageType.Magic));
                return;
            }

            player.SpellConduitToAttune = null;
            player.Session.Network.EnqueueSend(new GameMessageSystemChat($"{Name} successfully attuned to {spell.Name}.", ChatMessageType.Magic));

            Name = $"Spell Conduit: {spell.Name}";
            Level = (int)spellLevel;
            Use = $"Use this conduit to cast {spell.Name} without the aid of magical implements.";
            LongDesc = null;
            SpellDID = spell.Id;
            IconId = spell.IconID;
            ApplyCooldown(spell);
            if (spell.IsSelfTargeted)
                IconOverlayId = 0x060013F3;
            switch(spellLevel)
            {
                default:
                case 1:
                    IconUnderlayId = 0x060013F4;
                    break;
                case 2:
                    IconUnderlayId = 0x060013F5;
                    break;
                case 3:
                    IconUnderlayId = 0x060013F6;
                    break;
                case 4:
                    IconUnderlayId = 0x060013F7;
                    break;
                case 5:
                    IconUnderlayId = 0x060013F8;
                    break;
                case 6:
                    IconUnderlayId = 0x060013F9;
                    break;
                case 7:
                    IconUnderlayId = 0x06001F63;
                    break;
            }
            player.Session.Network.EnqueueSend(new GameMessageUpdateObject(this));
        }

        public void StartCooldown(Player player)
        {
            player.EnchantmentManager.StartCooldown(this);
        }
    }
}
