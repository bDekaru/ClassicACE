using System;
using System.Collections.Generic;
using System.Text;

namespace ACE.Entity.Enum
{
    /// <summary>
    /// Determines optional AI abilities
    /// </summary>
    [Flags]
    public enum AiOption
    {
        None         = 0,
        CanOpenDoors = 1,
        NeverJumps   = 2,
        Flies        = 4, // CustomDM: flies over ledges and pits instead of dropping and jumping
        Flees        = 8
    };
}
