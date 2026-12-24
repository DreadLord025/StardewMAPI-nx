using System.Collections.Generic;
using FixtureMonitorTarget;
using HarmonyLib;

namespace StardewModdingAPI
{
    public enum LogLevel
    {
        Trace = 0,
    }

    public interface IMonitor
    {
        bool IsVerbose { get; }

        void Log(string message, LogLevel level = LogLevel.Trace);

        void LogOnce(string message, LogLevel level = LogLevel.Trace);

        void VerboseLog(string message);
    }
}

namespace FixtureMonitorMod
{
    public static class MonitorHolder
    {
        public static StardewModdingAPI.IMonitor? MonitorObject;
    }

    [HarmonyPatch(typeof(MonitorTargets), nameof(MonitorTargets.Ping))]
    public static class MonitorLoggingPatch
    {
        [HarmonyTranspiler]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            // Would throw NullReferenceException in the host if MonitorObject is not seeded.
            MonitorHolder.MonitorObject!.Log("host monitor seeded");
            if (!MonitorHolder.MonitorObject.IsVerbose)
            {
                MonitorHolder.MonitorObject.LogOnce("not verbose");
            }

            return instructions;
        }
    }
}
