using System.Reflection;
using System.Runtime.InteropServices;
using Force.DeepCloner;
using Microsoft.Xna.Framework;

namespace StardewValley;

/// <summary>Synthetic mirror of StardewValley.LocalMultiplayer (1.6.15 shape, no Reflection.Emit).</summary>
public class LocalMultiplayer
{
    public delegate void StaticInstanceMethod(object staticVarsHolder);

    internal static List<FieldInfo> staticFields;
    internal static List<object> staticDefaults;
    public static Type StaticVarHolderType;
    public static StaticInstanceMethod StaticSetDefault;
    public static StaticInstanceMethod StaticSave;
    public static StaticInstanceMethod StaticLoad;
    public static int InitializeCalls;
    public static int GenerateCalls;

    public static bool IsLocalMultiplayer(bool is_local_only = false)
    {
        if (is_local_only)
        {
            return false;
        }

        return GameRunner.instance.gameInstances.Count > 1;
    }

    public static void Initialize()
    {
        InitializeCalls++;
        GetStaticFieldsAndDefaults();
        GenerateDynamicMethodsForStatics();
    }

    private static void GetStaticFieldsAndDefaults()
    {
        staticFields = new List<FieldInfo> { typeof(FixtureStatics).GetField(nameof(FixtureStatics.Value)) };
        staticDefaults = new List<object> { FixtureStatics.DefaultObject };
    }

    private static void GenerateDynamicMethodsForStatics()
    {
        GenerateCalls++;
        StaticVarHolderType = typeof(StaticVarHolderPlaceholder);
        StaticSetDefault = static holder => { };
        StaticSave = static holder => { };
        StaticLoad = static holder => { };
    }
}

public sealed class StaticVarHolderPlaceholder
{
}

public sealed class CloneMarker
{
    public CloneMarker(string name)
    {
        Name = name;
    }

    public string Name { get; }

    public CloneMarker Copy() => new CloneMarker(Name);
}

public static class FixtureStatics
{
    public static object Value;
    public static readonly object DefaultObject = new CloneMarker("default");
}

public static class ProcessKillProbe
{
    public static int KillCalls;
    public static int ExecuteCalls;
}

public class InstanceGame
{
    public object staticVarHolder;
}

public class GameLocation
{
    public object map;

    // Shapes used by the npc-update-lod pass (GameLocation.updateCharacters -> Character.update).
    public Event currentEvent;
    public bool IsTemporary { get; set; }
    public FarmerCollection farmers = new FarmerCollection();
    public List<NPC> characters = new List<NPC>();
    public int UpdateTicks;

    protected virtual void updateCharacters(Microsoft.Xna.Framework.GameTime time)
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
}

public class GameWindow
{
    public IntPtr Handle { get; set; }
}

public class Game1 : InstanceGame
{
    public static Game1 game1;
    public static GraphicsDeviceManager graphics = new GraphicsDeviceManager();
    public static int TakeMapScreenshotCalls;
    public static int TakeMapScreenshotCoreCalls;

    // Shapes used by the content-cache pass hook (Game1.currentLocation.map / mapDisplayDevice / content / gameMode).
    public static GameLocation currentLocation { get; set; }
    public static object mapDisplayDevice;
    public static object content;
    public static byte gameMode { get; set; }

    // Shapes used by the npc-update-lod pass helper.
    public static int ticks;
    public static bool eventUp;
    public static bool timePasses = true;
    public static bool festival;

    public static bool shouldTimePass(bool ignorePauseMenu = false) => timePasses;

    public static bool isFestival() => festival;

    public bool Initialized { get; private set; }

    public bool ContentLoaded { get; private set; }

    public void Instance_Initialize()
    {
        Initialized = true;
    }

    public void LoadContent()
    {
        ContentLoaded = true;
    }

    public void Instance_LoadContent()
    {
        ContentLoaded = true;
    }

    public void loadForNewGame(bool loadedGame)
    {
    }

    public void Draw(Microsoft.Xna.Framework.GameTime gameTime)
    {
    }

    public void exitEvent(object sender, EventArgs args)
    {
    }

    public string takeMapScreenshot(float? in_scale, string screenshot_name, Action onDone)
    {
        TakeMapScreenshotCalls++;
        return takeMapScreenshot(null, 1f, screenshot_name, onDone);
    }

    private string takeMapScreenshot(GameLocation screenshotLocation, float scale, string screenshot_name, Action onDone)
    {
        TakeMapScreenshotCoreCalls++;
        return screenshot_name ?? "map.png";
    }
}

public class GameRunner
{
    public static GameRunner instance;
    public List<Game1> gameInstances = new List<Game1>();
    public Game1 gamePtr;
    public bool shouldLoadContent;
    public bool ConstructorRan;

    public Microsoft.Xna.Framework.Content.ContentManager Content { get; } = new Microsoft.Xna.Framework.Content.ContentManager();

    public GameRunner()
    {
        Content.RootDirectory = "Content";
        LocalMultiplayer.Initialize();
        ConstructorRan = true;
        Exiting += ExitHandler;
    }

    public event EventHandler Exiting;

    public virtual void ExecuteForInstances(Action<Game1> action)
    {
        ProcessKillProbe.ExecuteCalls++;
        Game1 game = Game1.game1;
        if (game != null)
        {
            SaveInstance(game);
        }

        foreach (Game1 gameInstance in gameInstances)
        {
            LoadInstance(gameInstance);
            action(gameInstance);
            SaveInstance(gameInstance);
        }

        if (game != null)
        {
            LoadInstance(game);
        }
        else
        {
            Game1.game1 = null;
        }
    }

    public virtual void AddGameInstance(PlayerIndex player_index)
    {
        Game1 game = Game1.game1;
        if (game != null)
        {
            SaveInstance(game, force: true);
        }

        if (gameInstances.Count > 0)
        {
            Game1 game2 = gameInstances[0];
            LoadInstance(game2);
            SaveInstance(game2, force: true);
        }

        Game1 game3 = CreateGameInstance();
        gameInstances.Add(game3);
        if (gamePtr == null)
        {
            gamePtr = game3;
        }

        if (gameInstances.Count > 0)
        {
            game3.staticVarHolder = Activator.CreateInstance(LocalMultiplayer.StaticVarHolderType);
            SetInstanceDefaults(game3);
            LoadInstance(game3);
        }

        Game1.game1 = game3;
        game3.Instance_Initialize();
        if (shouldLoadContent)
        {
            game3.Instance_LoadContent();
        }

        SaveInstance(game3);
        if (game != null)
        {
            LoadInstance(game);
        }
        else
        {
            Game1.game1 = null;
        }
    }

    public virtual Game1 CreateGameInstance(PlayerIndex player_index = PlayerIndex.One, int index = 0) => new Game1();

    private static void SetInstanceDefaults(InstanceGame instance)
    {
        for (int i = 0; i < LocalMultiplayer.staticDefaults.Count; i++)
        {
            object value = LocalMultiplayer.staticDefaults[i];
            if (value != null)
            {
                value = global::Force.DeepCloner.DeepClonerExtensions.DeepClone(value);
            }

            LocalMultiplayer.staticFields[i].SetValue(null, value);
        }

        SaveInstance(instance);
    }

    public static void SaveInstance(InstanceGame instance, bool force = false)
    {
        if (force || LocalMultiplayer.IsLocalMultiplayer())
        {
            if (instance.staticVarHolder == null)
            {
                instance.staticVarHolder = Activator.CreateInstance(LocalMultiplayer.StaticVarHolderType);
            }

            LocalMultiplayer.StaticSave?.Invoke(instance.staticVarHolder);
        }
    }

    public static void LoadInstance(InstanceGame instance, bool force = false)
    {
        Game1.game1 = instance as Game1;
        if ((force || LocalMultiplayer.IsLocalMultiplayer()) && instance.staticVarHolder != null)
        {
            LocalMultiplayer.StaticLoad?.Invoke(instance.staticVarHolder);
        }
    }

    public void ExitHandler(object sender, EventArgs args)
    {
        ExecuteForInstances(instance => instance.exitEvent(sender, args));
        System.Diagnostics.Process.GetCurrentProcess().Kill();
    }
}

/// <summary>Synthetic mirror of StardewValley.LocalizedContentManager (1.6.15 shape: cached TitleContainer.Location + ContentManager.RootDirectory).</summary>
public class LocalizedContentManager : Microsoft.Xna.Framework.Content.ContentManager
{
    private string _CachedContentRoot;

    public string GetContentRoot()
    {
        if (_CachedContentRoot == null)
        {
            string location = Microsoft.Xna.Framework.TitleContainer.Location;
            _CachedContentRoot = System.IO.Path.Combine(location, RootDirectory);
        }

        return _CachedContentRoot;
    }
}

/// <summary>Synthetic mirror of StardewValley.Item (1.6.15 shape: inherited virtual ShouldSerialize{field}).</summary>
public abstract class Item
{
    public int parentSheetIndex = -1;

    /// <summary>Mirrors StardewValley.Item.ShouldSerializeparentSheetIndex.</summary>
    public virtual bool ShouldSerializeparentSheetIndex() => parentSheetIndex != -1;
}

/// <summary>Concrete Item-derived fixture type that inherits ShouldSerializeparentSheetIndex.</summary>
public class FixtureObject : Item
{
}

/// <summary>Abstract intermediate Tool-shaped fixture type.</summary>
public abstract class FixtureTool : Item
{
}

/// <summary>Concrete depth-2 Item-derived fixture type (Tool-shaped) that inherits ShouldSerializeparentSheetIndex.</summary>
public class FixtureAxe : FixtureTool
{
}

/// <summary>Concrete Item-derived fixture type that already overrides ShouldSerializeparentSheetIndex and must be left unchanged.</summary>
public class FixtureSpecialItem : Item
{
    /// <inheritdoc />
    public override bool ShouldSerializeparentSheetIndex() => true;
}
