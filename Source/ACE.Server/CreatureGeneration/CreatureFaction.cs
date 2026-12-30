using System.Collections.Generic;
using System.Text.Json.Serialization;

using ACE.Entity.Enum;

namespace ACE.Server.CreatureGeneration
{
    /// <summary>
    /// A sub-family of a creature type: a group with its own origin, loyalty or home, or the whole type when it has no such groups.
    /// It says who helps whom, and what of its type's traits it has differently.
    /// </summary>
    public class CreatureFaction
    {
        /// <summary>
        /// Null when it is the whole type
        /// </summary>
        public string Family { get; set; }

        /// <summary>
        /// The macro region (landblock_description) whose creatures of the type all belong here, whatever their name
        /// </summary>
        public string Region { get; set; }

        /// <summary>
        /// The landblocks (hexadecimal) of which the same is true: its strongholds, manned by creatures that serve others elsewhere
        /// </summary>
        public List<string> Landblocks { get; set; } = new();

        /// <summary>
        /// The power it serves, across creature types: those of one allegiance help each other
        /// </summary>
        public string Allegiance { get; set; }

        /// <summary>
        /// Who else it helps and who it never helps, on either side's word: a "Type/family", or a "Type" for all of it.
        /// Foes don't attack each other.
        /// </summary>
        public List<string> Allies { get; set; } = new();
        public List<string> Foes { get; set; } = new();

        /// <summary>
        /// Its own traits, null for its type's. The toughness is a solo creature's: a group creature's size already says how much health it has.
        /// </summary>
        public double? Toughness { get; set; }
        public string Defense { get; set; }
        public string Tempo { get; set; }
        public double? Speed { get; set; }

        /// <summary>
        /// Who they are, for whoever edits the file
        /// </summary>
        public string Note { get; set; }

        /// <summary>
        /// The creatures that belong here by weenie, before any name
        /// </summary>
        public List<uint> Wcids { get; set; } = new();
        public List<string> Names { get; set; } = new();

        [JsonIgnore]
        public CreatureType Type { get; set; }

        /// <summary>
        /// The factions its creatures help, itself included
        /// </summary>
        [JsonIgnore]
        public HashSet<CreatureFaction> Helps { get; } = new();

        /// <summary>
        /// The factions its creatures never help, not even as their FriendType
        /// </summary>
        [JsonIgnore]
        public HashSet<CreatureFaction> Opposes { get; } = new();

        public CreatureTraits Over(CreatureTraits type, bool solo) => new()
        {
            Toughness = (solo ? Toughness : null) ?? type.Toughness,
            Defense = Defense ?? type.Defense,
            Tempo = Tempo ?? type.Tempo,
            Speed = Speed ?? type.Speed,
        };

        /// <summary>
        /// Creatures of one type help each other unless they are foes or serve different powers; others need a shared allegiance or an alliance
        /// </summary>
        internal bool IsAllyOf(CreatureFaction other)
        {
            if (IsFoeOf(other))
                return false;

            if (other.IsIn(Allies) || IsIn(other.Allies))
                return true;

            return Allegiance == null || other.Allegiance == null ? Type == other.Type : Allegiance == other.Allegiance;
        }

        internal bool IsFoeOf(CreatureFaction other) => other.IsIn(Foes) || IsIn(other.Foes);

        private bool IsIn(List<string> names) => names.Contains(Type.ToString()) || names.Contains(ToString());

        public override string ToString() => Family == null ? Type.ToString() : $"{Type}/{Family}";
    }
}
