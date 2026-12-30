// Minimal synthetic mirror of the Stardew Valley 1.6.15 types touched by the npc-update-lod pass:
// Game1 (ticks/eventUp/currentLocation/shouldTimePass/isFestival), GameLocation
// (updateCharacters -> Character.update, currentEvent/farmers/IsTemporary), Character
// (controller/forceUpdateTimer/isMoving/update), NPC (temporaryController/currentScheduleDelay/
// IsWalkingInSquare/DirectionsToNewLocation), Monster/Horse and the MonoGame GameTime shape.
using Microsoft.Xna.Framework;

namespace Microsoft.Xna.Framework
{
    public class GameTime
    {
        public TimeSpan TotalGameTime { get; set; }
        public TimeSpan ElapsedGameTime { get; set; }
        public bool IsRunningSlowly { get; set; }

        public GameTime()
        {
        }

        public GameTime(TimeSpan totalGameTime, TimeSpan elapsedGameTime)
        {
            TotalGameTime = totalGameTime;
            ElapsedGameTime = elapsedGameTime;
        }

        public GameTime(TimeSpan totalRealTime, TimeSpan elapsedRealTime, bool isRunningSlowly)
        {
            TotalGameTime = totalRealTime;
            ElapsedGameTime = elapsedRealTime;
            IsRunningSlowly = isRunningSlowly;
        }
    }
}

namespace StardewValley
{
    using Microsoft.Xna.Framework;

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
        private readonly List<Farmer> _farmers = new();

        public int Count => _farmers.Count;

        public void Add(Farmer farmer) => _farmers.Add(farmer);
    }

    public static class BclRefs
    {
        public static string Touch()
        {
            // Keeps the System.Console type/method references in the fixture module (the helper's diag log).
            if (DateTime.UtcNow.Year == 1)
            {
                Console.WriteLine("touch");
            }

            return Environment.GetEnvironmentVariable("STARDEWMAPI_NPC_LOD");
        }
    }

    public class Game1
    {
        public static int ticks;
        public static bool eventUp;
        public static bool timePasses = true;
        public static bool festival;

        private static GameLocation _currentLocation;

        public static GameLocation currentLocation
        {
            get => _currentLocation;
            set => _currentLocation = value;
        }

        public static bool shouldTimePass(bool ignorePauseMenu = false) => timePasses;

        public static bool isFestival() => festival;

        public static void Reset()
        {
            ticks = 0;
            eventUp = false;
            timePasses = true;
            festival = false;
            _currentLocation = null;
        }
    }

    public class GameLocation
    {
        public Event currentEvent;
        public bool IsTemporary { get; set; }
        public FarmerCollection farmers = new();
        public List<NPC> characters = new();

        protected virtual void updateCharacters(GameTime time)
        {
            bool flag = Game1.shouldTimePass();
            for (int num = characters.Count - 1; num >= 0; num--)
            {
                NPC nPC = characters[num];
                if (nPC != null && (flag || nPC is Characters.Horse || nPC.forceUpdateTimer > 0))
                {
                    nPC.currentLocation = this;
                    nPC.update(time, this);
                }
                else if (nPC != null)
                {
                    if (nPC.hasJustStartedFacingPlayer)
                    {
                        nPC.updateFaceTowardsFarmer(time, this);
                    }

                    nPC.updateEmote(time);
                }
            }
        }

        public void TickCharacters(GameTime time) => updateCharacters(time);
    }

    public class Character
    {
        public PathFindController controller;
        public int forceUpdateTimer;
        public bool hasJustStartedFacingPlayer;
        public bool moving;
        public GameLocation currentLocation;

        public int UpdateCalls;
        public GameTime LastTime;
        public long LastElapsedTicks;
        public long LastTotalTicks;
        public bool LastSlowly;
        public int LastSpeedDuringUpdate;
        public int SpeedSetCalls;
        public bool ThrowOnUpdate;

        private int _speed = 2;

        public int speed
        {
            get => _speed;
            set
            {
                _speed = value;
                SpeedSetCalls++;
            }
        }

        public virtual void update(GameTime time, GameLocation location)
        {
            UpdateCalls++;
            LastTime = time;
            if (ThrowOnUpdate)
            {
                throw new InvalidOperationException("npc-update-boom");
            }
            LastElapsedTicks = time.ElapsedGameTime.Ticks;
            LastTotalTicks = time.TotalGameTime.Ticks;
            LastSlowly = time.IsRunningSlowly;
            LastSpeedDuringUpdate = _speed;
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

        private bool _isWalkingInSquare;
        private object _directionsToNewLocation;

        public bool IsWalkingInSquare
        {
            get => _isWalkingInSquare;
            set => _isWalkingInSquare = value;
        }

        public object DirectionsToNewLocation
        {
            get => _directionsToNewLocation;
            set => _directionsToNewLocation = value;
        }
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
