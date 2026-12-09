using System;
using ACE.Server.Physics.Common;

namespace ACE.Server.Physics.Animation
{
    public class MovementSystem
    {
        public static float GetJumpHeight(float burden, uint jumpSkill, float power, float scaling)
        {
            power = Math.Clamp(power, 0.0f, 1.0f);

            var result = EncumbranceSystem.GetBurdenMod(burden) * (jumpSkill / (jumpSkill + 1300.0f) * 22.2f + 0.05f) * power / scaling;

            if (result < 0.35f)
                result = 0.35f;

            return result;
        }

        public static double GetRunRate(float burden, int runSkill, float scaling)
        {
            var loadMod = EncumbranceSystem.GetBurdenMod(burden);

            // The retail client compares for exactly 800 here: that one value jumps to 4.5 (ignoring load and scaling), while 801 and up
            // use the formula again, which levels off below 4.5. It looks like a retail bug, not a cap, but a player's client works out
            // its own rate with it, so a different rule here (such as >= 800) makes the server move the player at another speed.
            if (runSkill == 800)
                return 18.0f / 4.0f;
            else
                return ((loadMod * ((float)runSkill / (runSkill + 200) * 11) + 4) / scaling) / 4.0f;
        }

        public static int JumpStaminaCost(float power, float burden, bool pk)
        {
            if (pk)
                return (int)((power + 1.0f) * 100.0f);
            else
                return (int)Math.Ceiling((burden + 0.5f) * power * 8.0f + 2.0f);
        }

        public static float GetJumpPower(uint stamina, float burden, bool pk)
        {
            if (pk)
                return stamina / 100.0f - 1.0f;
            else
                return (stamina - 2.0f) / (burden * 8.0f + 4.0f);
        }
    }
}
