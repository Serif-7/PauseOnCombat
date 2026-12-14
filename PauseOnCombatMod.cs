using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace PauseOnCombat;

/// <summary>
/// The mod's settings: one Off | On switch under the mod on Settings > Mods.
/// </summary>
public sealed class PauseOnCombatSettings
{
    [Setting("Pause on combat",
             Hint = "Pause the game whenever one of your characters, in any squad, starts a fight or is attacked.")]
             public bool Enabled { get; set; } = true;

    // [Setting("Adjust Button Location",
    //          Hint = "Change the position of the Combat Pause toggle on the screen.")]
    //          Min = 0, Max = 60, Step = 5]
    //          public int ButtonRight { get; set; } = 0;
    //          public int ButtonButtom { get; set; } = 2;
}

/// <summary>
/// Pause on Combat: pauses the game (as the pause key does) the moment combat starts for any of the player's characters.
///
/// It works entirely from the per-frame snapshot, so it never touches the simulation and cannot affect determinism or saves:
///   - a player character whose <see cref="CharacterSnapshot.InCombat"/> goes false -> true (it started fighting), or
///   - an NPC whose <see cref="CharacterSnapshot.FightsPlayer"/> goes false -> true (it started attacking one of ours,
///     which also catches a passive or fleeing character that doesn't fight back).
/// </summary>
public sealed class PauseOnCombatMod : IMod
{
    readonly PauseOnCombatSettings _settings = new();

    // Who was already in a fight last frame, so we only react to new fights.
    readonly HashSet<CharacterId> _fighting = [];
    readonly HashSet<CharacterId> _now = [];

    // The world the sets belong to; a load or new game starts over without pausing.
    int _world = -1;

    /// <summary>
    /// The toggle's hover text, shared by the Faithful HUD button and the Meitou HUD pill.
    /// </summary>
    const string ToggleTooltip =
        "Pause the game when one of your characters starts a fight or is attacked. Turns off when triggered.";

    float _uiScale = 1;
    internal float UiScale => _uiScale;

    ModContext _context = null!;
    ModSettingsGroup _group = null!;

    public void Initialize(ModContext context)
    {
        _context = context;
        _group = context.AddSettings(_settings);   // the player's saved value is applied before this returns
        context.AddUi(new PauseOnCombatHud(this));             // Faithful UI: drawn only while the Faithful HUD shows
        context.MeitouUi.AddUtilityPill("toggle", 0, DrawPill);  // Meitou UI: drawn only while the Meitou HUD shows
        context.AddFrame(OnFrame);
        context.Log($"loaded (pause on combat: {(_settings.Enabled ? "on" : "off")})");
    }

    /// <summary>
    /// Whether pausing on combat is switched on (the HUD button reads it).
    /// </summary>
    bool Enabled => _settings.Enabled;

    /// <summary>
    /// Flips the switch as the Settings page does: the page shows it, Changed is raised and the value is saved. Host thread.
    /// </summary>
    void Toggle() => SetEnabled(!_settings.Enabled);

    /// <summary>
    /// Sets the switch as the Settings page does: the page and the HUD button show it, Changed is raised and the value is saved. Host thread.
    /// </summary>
    void SetEnabled(bool on)
    {
        var enabled = _group.Settings.First(s => s.Key == nameof(PauseOnCombatSettings.Enabled));
        enabled.Set(on);
    }


    /// <summary>
    /// The Meitou HUD's toggle: a pill just above the Command Dock's speed controls, its pip lit while pausing on combat is on. The pill's
    /// slot is 92 logical px wide, so the label is short and the tooltip says the rest. Host thread, each HUD frame.
    /// </summary>
    void DrawPill(MeitouHudContext hud, IMeitouCanvas ui, UiRect rect)
    {
        if (ui.StanceToggle("toggle", rect, "Combat", Enabled, tooltip: ToggleTooltip)) Toggle();
    }

    /// <summary>
    /// Once a frame on the host's thread. Must not touch the world: it only reads the snapshot and calls the interface's pause.
    /// </summary>
    void OnFrame(ModFrame frame) {

        _uiScale = frame.UiScale; //Your UiScale was declared locally in OnFrame, but you never assign it to _uiScale. Consequently, mod.UiScale remains 1 regardless of the actual game UI scale.

        bool newWorld = frame.WorldNumber != _world;
        if (newWorld)
        {
            _world = frame.WorldNumber;
            _fighting.Clear();
        }

        _now.Clear();
        string? starter = null;

        foreach (var c in frame.Snapshot.Characters)
        {
            bool fight = c.IsPlayer ? c.InCombat : c.FightsPlayer;
            if (!fight) continue;

            _now.Add(c.Id);
            if (starter is null && !_fighting.Contains(c.Id)) starter = c.Name;
        }

        // Swap: this frame's fighters become the baseline for the next.
        _fighting.Clear();
        _fighting.UnionWith(_now);

        // Tracking runs even while switched off, so turning it on mid-fight doesn't pause at once.
        // On a fresh world (load, new game) fights already under way only set the baseline.
        if (starter is null || newWorld || !_settings.Enabled) return;
        if (frame.Paused) return;   // already stopped (menu, player pause)

        if (_context.Interface.Pause(true)) {
            frame.Notify(_context.Tr($"Combat started ({starter}): game paused"));
            SetEnabled(false);   // one-shot: the button shows OFF until the player turns it back on
        }

    }

    /// <summary>
    /// A button on the Faithful HUD, next to the time and speed controls, that turns pausing on combat on and off.
    /// </summary>
    public sealed class PauseOnCombatHud(PauseOnCombatMod mod) : IUiExtension
    {
        public string Id => "pause-on-combat";

        public void Register(UiRegistration registration)
        {
            string toggle = registration.RegisterAction("toggle", _ => mod.Toggle());

            // Kenshi's standard button look; its normal / highlighted / pushed states come with the skin
            string buttonStyle = registration.RegisterStyle("button", new UiStyle
            {
                Skin = "Kenshi_Button1Skin",
                TextAlign = "Center",
            });

            registration.AddScreenControls(UiScreens.Hud, "SpeedButtonsPanel", UiAnchorPlacement.Above, _ => {

                float UiScale = mod.UiScale;

                return new UiNode("pause-on-combat-toggle", UiNodeKind.Button)
                {
                    Style = buttonStyle,
                    Placement = new UiPlacement(Width: 150 * UiScale, Height: 26 * UiScale, Right: 40 * UiScale, Bottom: 4 * UiScale),
                                           Text = mod.Enabled ? "Combat pause: ON" : "Combat pause: OFF",
                                           //TextColour = mod.Enabled ? new Vector4(0.55f, 0.9f, 0.55f, 1) : new Vector4(0.75f, 0.75f, 0.75f, 1),
                                           Tooltip = ToggleTooltip,
                                           Action = toggle,
                };
            });

        }
    }
}
