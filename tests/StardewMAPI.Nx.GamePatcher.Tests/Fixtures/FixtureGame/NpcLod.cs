// Minimal synthetic shapes for the npc-update-lod pass (in-memory GameLocation.updateCharacters
// fixtures used by the unit tests only; the behavioral tests use FixtureNpcLod).
using Microsoft.Xna.Framework;

namespace StardewValley
{
    public class PathFindController
    {
    }

    public class Event
    {
    }

    public class Farmer
    {
    }

    public class FarmerCollection
    {
        private readonly List<Farmer> _farmers = new List<Farmer>();

        public int Count => _farmers.Count;

        public void Add(Farmer farmer) => _farmers.Add(farmer);
    }

    public static class NpcLodBclRefs
    {
        public static string Touch()
        {
            if (DateTime.UtcNow.Year == 1)
            {
                Console.WriteLine("touch");
            }

            return Environment.GetEnvironmentVariable("STARDEWMAPI_NPC_LOD");
        }
    }

    public class Character
    {
        public PathFindController controller;
        public int forceUpdateTimer;
        public bool hasJustStartedFacingPlayer;
        public bool moving;
        public GameLocation currentLocation;
        public int speed { get; set; } = 2;
        public int UpdateCalls;

        public virtual void update(GameTime time, GameLocation location)
        {
            UpdateCalls++;
        }

        public virtual void updateFaceTowardsFarmer(GameTime time, GameLocation location)
        {
        }

        public virtual void updateEmote(GameTime time)
        {
        }

        public virtual bool isMoving() => moving;
    }

    public class NPC : Character
    {
        public PathFindController temporaryController;
        public float currentScheduleDelay;
        public bool IsWalkingInSquare { get; set; }
        public object DirectionsToNewLocation { get; set; }
    }
}

namespace StardewValley.Monsters
{
    public class Monster : NPC
    {
    }
}

namespace StardewValley.Characters
{
    public class Horse : NPC
    {
    }
}
