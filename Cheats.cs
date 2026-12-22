using System;

namespace StageTourTourFilter
{
    // Crowd Energy and Octane meter locks. The meters are ordinary numbers inside the running song, found by field NAME
    // each second, so this keeps working after a game update (a Cheat Engine table cannot do that: these objects are
    // created fresh for every song and have no fixed address).
    internal static class Cheats
    {
        // returns true if at least one of the objects was found and looked right
        public static bool Apply(IntPtr controller, bool crowd, bool octane)
        {
            if (controller == IntPtr.Zero) return false;
            IntPtr cfg;
            if (!CheatProbe.ObjField(controller, "<EngineConfig>k__BackingField", out cfg))
            {
                IntPtr eng;
                if (!CheatProbe.ObjField(controller, "_engine", out eng) || !CheatProbe.ObjField(eng, "_config", out cfg)) return false;
            }
            if (CheatProbe.ObjClassName(cfg) != "EngineConfig") return false;
            bool any = false;
            IntPtr m;
            if (crowd && CheatProbe.ObjField(cfg, "<HealthBar>k__BackingField", out m) && CheatProbe.ObjClassName(m) == "HealthBar")
            {
                any |= Fill(m);
                CheatProbe.WriteSized(m, "<HasFailed>k__BackingField", 1, 0);
            }
            if (octane && CheatProbe.ObjField(cfg, "<StarPowerProvider>k__BackingField", out m) && CheatProbe.ObjClassName(m) == "StarPowerProvider")
                any |= Fill(m);
            return any;
        }

        // meter value (TickAmount) := full value (FullBarTicks)
        private static bool Fill(IntPtr meter)
        {
            long full;
            if (!CheatProbe.ReadSized(meter, "FullBarTicks", 8, out full) || full <= 0 || full > 10000000) return false;
            return CheatProbe.WriteSized(meter, "<TickAmount>k__BackingField", 8, full);
        }
    }
}
