using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using InControl;
using Modding;
using Modding.Converters;
using Newtonsoft.Json;
using Satchel;
using Satchel.BetterMenus;
using SFCore.Utils;
using System.Collections.Generic;
using UnityEngine;


namespace AbsRadClimbPractice {
    public enum TeleportPosition {
        TopRight,
        TopMid,
        TopLeft,
    }

    public class AbsRadClimbPractice : Mod, ICustomMenuMod, IGlobalSettings<GlobalSettings> {
        internal static AbsRadClimbPractice instance;
        private Menu menuRef = null;
        private ClimbPracticeBehaviour behaviour = null;
        
        
        public AbsRadClimbPractice() : base("Absolute Radiance Climb Practice") => instance = this;

        public static GlobalSettings globalSettings { get; private set; } = new();
        public void OnLoadGlobal(GlobalSettings s) => globalSettings = s;
        public GlobalSettings OnSaveGlobal() => globalSettings;

        public MenuScreen GetMenuScreen(MenuScreen modListMenu, ModToggleDelegates? toggleDelegates) {
            menuRef ??= new Menu(
                name: "AbsRad Climb Practice Settings",
                elements: new Element[] {
                    new HorizontalOption(
                        name: "Enabled",
                        description: "Toggling during a fight may cause weird behaviour",
                        values: new string[] { "False", "True" },
                        applySetting: index => {
                            globalSettings.enabled = index == 1;
                            if (behaviour != null)
                                behaviour.enabled = globalSettings.enabled;
                        },
                        loadSetting: () => globalSettings.enabled ? 1 : 0
                    ),
                    new HorizontalOption(
                        name: "Reset on Damage",
                        description: "",
                        values: new string[] { "False", "True" },
                        applySetting: index => {
                            globalSettings.resetOnDamage = index == 1;
                        },
                        loadSetting: () => globalSettings.resetOnDamage ? 1 : 0
                    ),
                    Blueprints.KeyAndButtonBind(
                        name: "Climb Reset Keybind",
                        keyBindAction: globalSettings.keyBinds.ResetClimbKey,
                        buttonBindAction: globalSettings.keyBinds.ResetClimbBtn
                    ),
                    new CustomSlider(
                        name: "Health On Reset",
                        storeValue: value => globalSettings.knightHealth = (int)value,
                        loadValue: () => globalSettings.knightHealth,
                        minValue: 1,
                        maxValue: 9,
                        wholeNumbers: true
                    ),
                    new CustomSlider(
                        name: "Soul On Reset",
                        storeValue: value => globalSettings.soul = (int)value,
                        loadValue: () => globalSettings.soul,
                        minValue: 0,
                        maxValue: 198,
                        wholeNumbers: true
                    ),
                    new HorizontalOption(
                        name: "Radiance Position On Reset",
                        description: "",
                        values: new string[] { "Top Right", "Top Mid", "Top Left" },
                        applySetting: index => {
                            globalSettings.teleportPosition = (TeleportPosition)index;
                        },
                        loadSetting: () => (int)globalSettings.teleportPosition
                    ),
                    new CustomSlider(
                        name: "Radiance Health On Reset",
                        storeValue: value => globalSettings.radianceHealth = (int)value,
                        loadValue: () => globalSettings.radianceHealth,
                        minValue: 1,
                        maxValue: 100,
                        wholeNumbers: true
                    ),
                    new HorizontalOption(
                        name: "Platform Teleport Target",
                        description: "Climb platform, counted from the bottom",
                        values: ClimbPracticeBehaviour.ClimbPlatformLabels,
                        applySetting: index => {
                            globalSettings.teleportPlatform = index;
                        },
                        loadSetting: () => Mathf.Clamp(globalSettings.teleportPlatform, 0, ClimbPracticeBehaviour.ClimbPlatformNames.Length - 1)
                    ),
                    Blueprints.KeyAndButtonBind(
                        name: "Platform Teleport Keybind",
                        keyBindAction: globalSettings.keyBinds.TeleportPlatformKey,
                        buttonBindAction: globalSettings.keyBinds.TeleportPlatformBtn
                    ),
                }
            );

            return menuRef.GetMenuScreen(modListMenu);
        }

        public override void Initialize(Dictionary<string, Dictionary<string, GameObject>> preloadedObjects) {
            Log("Initializing");

            behaviour = GameManager.instance.gameObject.GetComponent<ClimbPracticeBehaviour>();

            if (behaviour == null)
                behaviour = GameManager.instance.gameObject.AddComponent<ClimbPracticeBehaviour>();

            behaviour.enabled = globalSettings.enabled;

            Log("Initialized");
        }

        public override string GetVersion() => GetType().Assembly.GetName().Version.ToString();

        public bool ToggleButtonInsideMenu => true;
    }

    public class GlobalSettings {
        [JsonConverter(typeof(PlayerActionSetConverter))]
        public KeyBinds keyBinds = new KeyBinds();

        public bool enabled = true;
        public bool resetOnDamage = false;
        public int knightHealth = 9;
        public int radianceHealth = 1;
        public int soul = 3;
        public TeleportPosition teleportPosition = TeleportPosition.TopMid;
        public int teleportPlatform = 0;
    }

    public class KeyBinds : PlayerActionSet {
        public PlayerAction ResetClimbKey;
        public PlayerAction ResetClimbBtn;
        public PlayerAction TeleportPlatformKey;
        public PlayerAction TeleportPlatformBtn;

        public KeyBinds() {
            ResetClimbKey = CreatePlayerAction("ResetClimbKey");
            ResetClimbBtn = CreatePlayerAction("ResetClimbBtn");
            TeleportPlatformKey = CreatePlayerAction("TeleportPlatformKey");
            TeleportPlatformBtn = CreatePlayerAction("TeleportPlatformBtn");
        }
    }
}
