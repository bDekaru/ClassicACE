using System;

namespace ACE.Entity.Enum
{
    /// <summary>
    /// The cultures with influence on a landblock (landblock_description.heritage_Influence).
    /// </summary>
    [Flags]
    public enum HeritageInfluence : byte
    {
        None      = 0x0,
        Aluvian   = 0x1,
        Gharundim = 0x2,
        Sho       = 0x4,
        All       = Aluvian | Gharundim | Sho
    }
}
