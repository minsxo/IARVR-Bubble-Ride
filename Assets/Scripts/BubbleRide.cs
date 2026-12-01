using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// "Bubble Ride" locomotion technique.
///
/// Flow: right trigger spawns a bubble in front of the player -> a grip boards it -> while riding,
/// holding a grip and pushing the hand moves the bubble the opposite way (faster push = faster ride,
/// slows down gradually on release, capped at maxSpeed) -> A button pops it and the player lands on the spot.
///
/// The bubble is purely visual (no collider). The player rig itself is moved, so coins are still
/// collected by the existing player capsule through LocomotionTechnique.OnTriggerEnter.
///
/// LocomotionTechnique calls <see cref="Tick"/> once per frame (deterministic order with the
/// respawn code). Add this component to the OVRCameraRigInteraction object (the one that has
/// LocomotionTechnique) to keep your Inspector tuning; otherwise LocomotionTechnique adds it at runtime.
/// </summary>
[DisallowMultipleComponent]
public class BubbleRide : MonoBehaviour
{
    public enum State { None, Spawned, Boarding, Riding, Landing }
    public enum InputMode { Auto, ForceKeyboard, ForceOVR }
    public enum PushMode { Stroke, HoldToThrust }

    [Header("Bubble")]
    [Tooltip("Diameter of the bubble in meters.")]
    public float bubbleDiameter = 2.5f;
    [Tooltip("How far in front of the head the bubble spawns (meters).")]
    public float spawnDistance = 2.0f;
    [Tooltip("Height of the bubble center above the rig origin (floor).")]
    public float bubbleCenterHeight = 1.0f;
    [Tooltip("The bubble can only be boarded while its center is within this horizontal distance of the head.")]
    public float boardMaxDistance = 4.0f;
    [Tooltip("Seconds the rig glides into the bubble when boarding.")]
    public float boardTime = 0.4f;
    [Tooltip("Vertical bobbing of a spawned (empty) bubble in meters.")]
    public float bobAmplitude = 0.05f;
    [Tooltip("Seconds of the pop animation.")]
    public float popDuration = 0.2f;
    [Tooltip("Optional material. If empty, a transparent material is created at runtime.")]
    public Material bubbleMaterial;
    [Tooltip("Body color of the bubble (alpha = how opaque the whole shell is).")]
    public Color bubbleColor = new Color(0.6f, 0.85f, 1f, 0.12f);
    [Tooltip("Rim (edge) color of the bubble; alpha = rim opacity. Makes the shell visible from outside and inside.")]
    public Color bubbleRimColor = new Color(0.85f, 0.95f, 1f, 0.8f);
    [Tooltip("Optional shader. If empty, 'BubbleRide/Bubble' (Assets/Scripts/BubbleRide.shader) is looked up by name.")]
    public Shader bubbleShader;

    [Header("Height / terrain following")]
    [Tooltip("Rig origin height above the ground while riding. The road under the start is at y = -0.2, so 0.8 puts the rig at y = 0.6 and keeps the 1.7 m capsule touching coins centered up to ~2.2 m (world y). Use 'Log Coin Clearance' (component context menu, Play mode) to verify.")]
    public float hoverHeight = 0.8f;
    [Tooltip("Extra offset between ground and rig origin when standing (0 for floor-level tracking).")]
    public float feetOffset = 0f;
    [Tooltip("Layers treated as ground.")]
    public LayerMask groundLayers = ~0;
    [Tooltip("Ground rays start this far above the rig.")]
    public float rayStartHeight = 2f;
    [Tooltip("Ground rays reach this far below the ray start point.")]
    public float rayLength = 20f;
    [Tooltip("Seconds used to smooth height changes on slopes.")]
    public float heightSmoothTime = 0.15f;
    [Tooltip("Also sample the ground this many seconds ahead so the bubble rises before a slope.")]
    public float lookAheadTime = 0.3f;
    [Tooltip("Colliders with these tags are never treated as ground.")]
    public string[] ignoredGroundTags = { "coin", "banner", "objectT", "selectionTaskStart", "done", "objectInteractionTask" };
    [Tooltip("Used when no ground is ever found below the rig.")]
    public float fallbackGroundY = 0f;

    [Header("Motion")]
    [Tooltip("Push strength: every frame of a push ADDS acceleration = (hand speed - handDeadzone) * pushGain to the bubble velocity (momentum blending), capped at 'acceleration'.")]
    public float pushGain = 8f;
    [Tooltip("Maximum push acceleration (m/s^2). Lower = a sideways push bends the path in a wider, smoother curve.")]
    public float acceleration = 10f;
    [Tooltip("Maximum horizontal speed (m/s).")]
    public float maxSpeed = 5f;
    [Tooltip("Exponential slow-down per second (applies all the time). Low = long gentle glide after a push.")]
    public float damping = 0.4f;
    [Tooltip("A push ends when the hand is slower than this (m/s); also subtracted from the hand speed.")]
    public float handDeadzone = 0.03f;
    [Tooltip("A push only starts when the hand is faster than this (m/s). Avoids hand tremor pushing the bubble while the grip is held.")]
    public float pushStartSpeed = 0.15f;
    [Tooltip("Low-pass time constant (s) for the hand velocity.")]
    public float handSmoothing = 0.05f;

    [Header("Push mode (compare in the headset)")]
    [Tooltip("Stroke: each hand stroke pushes (default). HoldToThrust: while the grip is held, the hand's offset from where the grip started gives continuous thrust. Right thumbstick click switches.")]
    public PushMode pushMode = PushMode.Stroke;
    [Tooltip("Both controllers can push; their pushes add up. Off = only the hand with the stronger push counts.")]
    public bool twoHandPush = false;

    [Header("Hold-to-thrust")]
    [Tooltip("Thrust acceleration (m/s^2) per meter of hand offset beyond the deadzone.")]
    public float thrustGain = 20f;
    [Tooltip("Hand offsets below this (m) give no thrust.")]
    public float thrustDeadzone = 0.04f;
    [Tooltip("Offset (m) at which the thrust reaches its maximum.")]
    public float thrustMaxOffset = 0.3f;
    [Tooltip("Maximum thrust acceleration (m/s^2).")]
    public float thrustMaxAccel = 5f;

    [Header("Look-to-steer")]
    [Tooltip("While the bubble moves, its velocity direction turns toward where you look (horizontal), at this rate in degrees per second. 0 = off. Speed stays the same.")]
    public float lookSteerDegPerSec = 0f;
    [Tooltip("No steering while the bubble moves more than this many degrees away from the look direction (e.g. when drifting backward).")]
    public float steerMaxAngle = 100f;
    [Tooltip("No steering below this speed (m/s).")]
    public float steerMinSpeed = 0.3f;

    [Header("In-headset tuning (left hand)")]
    [Tooltip("Left thumbstick up/down changes the first value of the current page, left/right the second; click the stick to switch page. Values are logged to the Console / logcat on every change.")]
    public bool enableTuning = true;
    [Tooltip("Seconds between steps while the thumbstick is held.")]
    public float tuneRepeatSeconds = 0.25f;
    [Tooltip("World-space debug panel on the left controller (X button shows/hides it). Not created in keyboard test mode.")]
    public bool showTuningPanel = true;
    public float panelFontSize = 16f;
    [Tooltip("Scale of the panel text. Text em height in meters = fontSize * 0.1 * scale.")]
    public float panelScale = 0.01f;
    public Vector2 panelSizeMeters = new Vector2(0.26f, 0.2f);
    [Tooltip("Panel position relative to the left controller anchor.")]
    public Vector3 panelLocalPosition = new Vector3(0f, 0.05f, 0.02f);
    [Tooltip("Tilt (degrees) of the panel toward the user's eyes.")]
    public float panelTiltDegrees = 60f;
    [Header("Push feedback")]
    [Range(0f, 1f)] public float hapticAmplitude = 0.5f;
    public float hapticDuration = 0.05f;
    [Tooltip("Log raw / derived hand speed and the resulting bubble speed while pushing.")]
    public bool logPushes = true;

    [Header("Landing")]
    [Tooltip("Seconds to settle onto the ground after popping.")]
    public float landingTime = 0.4f;

    [Header("Editor test mode (keyboard + mouse)")]
    public InputMode inputMode = InputMode.Auto;
    [Tooltip("Stand-in for the right trigger / later blowing: spawns the ride bubble, or traps the T object during a trial.")]
    public KeyCode blowKey = KeyCode.E;
    public KeyCode popKey = KeyCode.P;
    public KeyCode respawnKey = KeyCode.R;
    [Tooltip("Board the bubble (same as grip).")]
    public KeyCode boardKey = KeyCode.Space;
    [Tooltip("Key strokes: each press is one hand push; the bubble moves in the key's direction.")]
    public KeyCode forwardKey = KeyCode.W;
    public KeyCode backKey = KeyCode.S;
    public KeyCode leftKey = KeyCode.A;
    public KeyCode rightKey = KeyCode.D;
    [Tooltip("Peak simulated hand speed (m/s) of one key stroke. Bubble speed = (this - handDeadzone) * pushGain, capped at maxSpeed.")]
    public float keyStrokeHandSpeed = 1.5f;
    [Tooltip("Duration (s) of one key stroke.")]
    public float keyStrokeDuration = 0.3f;
    [Tooltip("Keyboard test mode: start a trial (calls SelectionTaskMeasure.StartOneTask) while the start panel is shown.")]
    public KeyCode taskStartKey = KeyCode.T;
    [Tooltip("Keyboard test mode: end the running trial (calls SelectionTaskMeasure.EndOneTask).")]
    public KeyCode taskEndKey = KeyCode.G;
    public KeyCode turnLeftKey = KeyCode.LeftArrow;
    public KeyCode turnRightKey = KeyCode.RightArrow;
    [Tooltip("Meters of simulated hand travel per mouse pixel.")]
    public float metersPerPixel = 0.003f;
    public float turnSpeedDegPerSec = 60f;
    public bool showKeyboardHud = true;
    [Tooltip("Keyboard test mode only: simulated eye height (m). Sets the local Y of the OVRCameraRig TrackingSpace child every LateUpdate (raises the camera and hand anchors); the rig root and the player capsule are not moved. Never applied when a real headset is used.")]
    public float testEyeHeight = 1.6f;

    [Header("Debug (read only)")]
    [SerializeField] State state = State.None;
    [SerializeField] Vector3 velocity;
    [SerializeField] float groundY;
    [SerializeField] bool keyboardMode;
    [SerializeField] float rawHandSpeed;       // OVRInput velocity magnitude, tracking space, m/s
    [SerializeField] float derivedHandSpeed;   // from position change per second, m/s
    [SerializeField] float worldHandSpeed;     // filtered, horizontal, world space, m/s
    [SerializeField] string groundHit = "(none yet)";

    public State CurrentState => state;
    public bool IsKeyboardMode => keyboardMode;

    // references taken from LocomotionTechnique
    Transform hmd;
    ParkourCounter parkourCounter;
    SelectionTaskMeasure selectionTaskMeasure;
    IBubbleInput input;
    LocomotionTechnique owner;
    Collider lastGroundCollider;
    Transform trackingSpace;
    BubbleGrab grab;
    BubbleDebugPanel panel;
    BubbleTurnComfort turn;
    int tunePage;
    class TuneParam
    {
        public string name; public Func<float> get; public Action<float> set;
        public float step, min, max; public string format;
        public string[] labels;   // optional names for discrete values (0, 1, ...)
        public string Show() { return labels != null ? labels[Mathf.Clamp(Mathf.RoundToInt(get()), 0, labels.Length - 1)] : get().ToString(format); }
    }
    readonly List<TuneParam> tuneParams = new List<TuneParam>();
    float panelUpdateTimer;
    float tuneRepeatTimer;
    bool pushActive;       // any hand is pushing / thrusting
    class HandPush
    {
        public bool hadGrip, active;
        public Vector3 gripStart, filtered, accel;
        public float speed, offset;
        public void Reset() { hadGrip = false; active = false; filtered = Vector3.zero; accel = Vector3.zero; speed = 0f; offset = 0f; }
    }
    readonly HandPush[] hands = { new HandPush(), new HandPush() };   // 0 = left, 1 = right
    float pushLogTimer;
    float lastHapticTime = -10f;
    Vector3 trackingSpaceOriginalLocalPos;
    bool eyeOffsetApplied;
    CapsuleCollider body;
    bool initialized;

    // bubble visuals
    GameObject bubble;
    Material bubbleMat;
    GameObject fx;
    Material fxMat;
    float fxTimer;
    Vector3 bubbleAnchor;      // rig-origin position the bubble hovers at while spawned/boarding
    float bobTime;

    // motion state
    float yVel;
    float boardT;
    Vector3 boardStart;
    Vector3 boardTarget;
    float lastGroundY;
    readonly RaycastHit[] hitBuf = new RaycastHit[16];

    public void Initialize(LocomotionTechnique loco)
    {
        owner = loco;
        hmd = loco.hmd != null ? loco.hmd.transform : transform;
        parkourCounter = loco.parkourCounter;
        selectionTaskMeasure = loco.selectionTaskMeasure;
        body = GetComponent<CapsuleCollider>();
        FindTrackingSpace();

        keyboardMode = inputMode == InputMode.ForceKeyboard ||
                       (inputMode == InputMode.Auto && Application.isEditor && !OVRManager.isHmdPresent);
        if (keyboardMode)
        {
            input = new KeyboardBubbleInput
            {
                blowKey = blowKey, popKey = popKey, respawnKey = respawnKey, metersPerPixel = metersPerPixel,
                boardKey = boardKey, forwardKey = forwardKey, backKey = backKey, leftKey = leftKey, rightKey = rightKey,
                strokeHandSpeed = keyStrokeHandSpeed, strokeDuration = keyStrokeDuration
            };
        }
        else
        {
            var ovr = new OvrBubbleInput(loco.leftController, loco.rightController);
            OVRCameraRig rig = GetComponentInChildren<OVRCameraRig>(true);
            if (rig != null) ovr.rightHandAnchor = rig.rightControllerAnchor != null ? rig.rightControllerAnchor : rig.rightHandAnchor;
            input = ovr;
        }
        if (input is KeyboardBubbleInput kbInput) kbInput.head = hmd;

        // Object-task bubble interaction (replaces grabbing with MyGrab).
        if (grab == null) grab = GetComponent<BubbleGrab>();
        if (grab == null) grab = gameObject.AddComponent<BubbleGrab>();
        grab.Initialize(this, input, selectionTaskMeasure);

        // The only turning: right-stick snap turn with a vignette (replaces Meta's turner).
        if (turn == null) turn = GetComponent<BubbleTurnComfort>();
        if (turn == null) turn = gameObject.AddComponent<BubbleTurnComfort>();
        turn.Initialize(hmd, input);

        // Bubble Ride is the only locomotion: switch off Meta's teleport / slide / step / turners / PlayerLocomotor.
        if (GetComponent<BubbleMetaLocomotionLock>() == null) gameObject.AddComponent<BubbleMetaLocomotionLock>();
        BuildTuneParams();

        // Tuning panel on the left hand (headset only).
        DestroyPanel();
        if (!keyboardMode && showTuningPanel)
        {
            OVRCameraRig panelRig = GetComponentInChildren<OVRCameraRig>(true);
            Transform leftAnchor = panelRig != null
                ? (panelRig.leftControllerAnchor != null ? panelRig.leftControllerAnchor : panelRig.leftHandAnchor)
                : null;
            if (leftAnchor != null)
                panel = BubbleDebugPanel.Create(leftAnchor, panelLocalPosition, panelTiltDegrees, panelFontSize, panelScale,
                    new Vector2(Mathf.Max(panelSizeMeters.x, 0.26f), Mathf.Max(panelSizeMeters.y, 0.2f)));
            else
                Debug.LogWarning("[BubbleRide] No left controller anchor found; tuning panel not created.");
        }
        lastGroundY = fallbackGroundY;
        initialized = true;
    }

    /// <summary>Called every frame from LocomotionTechnique.Update.</summary>
    public void Tick()
    {
        // Re-initialize if the runtime state was lost (e.g. scripts recompiled during Play mode).
        if ((!initialized || input == null || hmd == null) && owner != null) Initialize(owner);
        if (!initialized || input == null || hmd == null) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return;

        input.Update(dt);
        TickPopFx(dt);
        if (input is KeyboardBubbleInput kbHold) kbHold.holdMode = pushMode == PushMode.HoldToThrust;
        if (grab != null) grab.Tick(dt);
        TickTuning(dt);
        if (turn != null) turn.Tick(dt);
        if (keyboardMode) { TickKeyboardTurn(dt); TickKeyboardTaskKeys(); }

        // B / Y: the game mechanism teleports the player to the respawn point. Drop the bubble so they don't fight.
        bool respawn = parkourCounter != null && parkourCounter.parkourStart && input.RespawnHeld;
        if (respawn)
        {
            if (keyboardMode) transform.position = parkourCounter.currentRespawnPos; // simulate the game mechanism in test mode
            if (grab != null) grab.ResetState();
            ResetBubble();
            return;
        }

        // Priority: during a running trial the object bubble gets the blow / A press first;
        // otherwise they act on the ride bubble.
        bool popPressed = input.PopPressed;
        bool blowPressed = input.BlowPressed;
        if (popPressed && grab != null && grab.HandlePop())
        {
            // popped the object bubble; the object stays where it is
        }
        else if (popPressed && (state == State.Spawned || state == State.Boarding || state == State.Riding))
        {
            Pop();
        }
        else if (blowPressed && grab != null && grab.HandleBlow())
        {
            // trapping / holding an object: do not spawn a ride bubble
        }
        else if (blowPressed && (state == State.None || state == State.Spawned))
        {
            SpawnBubble();
        }

        switch (state)
        {
            case State.Spawned:
                bobTime += dt;
                if (input.GripDown && !TaskActive() && HorizontalDistanceToBubble() <= boardMaxDistance)
                    BeginBoarding();
                break;
            case State.Boarding:
                TickBoarding(dt);
                break;
            case State.Riding:
                TickRiding(dt);
                break;
            case State.Landing:
                TickLanding(dt);
                break;
        }
    }

    // ------------------------------------------------------------------ spawn / board / pop

    void SpawnBubble()
    {
        Vector3 head = hmd.position;
        Vector3 fwd = Vector3.ProjectOnPlane(hmd.forward, Vector3.up);
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        fwd.Normalize();
        Vector3 xz = head + fwd * spawnDistance;

        float g = SampleGroundOrLast(xz.x, xz.z, transform.position.y);
        bubbleAnchor = new Vector3(xz.x, g + feetOffset + hoverHeight, xz.z);

        DestroyBubble();
        bubble = CreateSphere("BubbleRide_Bubble", out bubbleMat);
        bubble.transform.localScale = Vector3.one * bubbleDiameter;
        bobTime = 0f;
        state = State.Spawned;
        velocity = Vector3.zero;
        PlaceBubbleVisual();
    }

    void BeginBoarding()
    {
        Vector3 rig = transform.position;
        Vector3 head = hmd.position;
        Vector3 headOffset = new Vector3(head.x - rig.x, 0f, head.z - rig.z);
        boardStart = rig;
        boardTarget = new Vector3(bubbleAnchor.x - headOffset.x, bubbleAnchor.y, bubbleAnchor.z - headOffset.z);
        boardT = 0f;
        velocity = Vector3.zero;
        ResetHands();
        yVel = 0f;
        state = State.Boarding;
    }

    void TickBoarding(float dt)
    {
        boardT += dt / Mathf.Max(0.01f, boardTime);
        float s = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(boardT));
        transform.position = Vector3.Lerp(boardStart, boardTarget, s);
        if (boardT >= 1f) state = State.Riding;
    }

    void Pop()
    {
        StartPopFx();
        DestroyBubble();
        velocity = Vector3.zero;
        ResetHands();
        yVel = 0f;
        // Lands on the spot: x/z stay, height eases down.
        state = State.Landing;
    }

    void ResetBubble()
    {
        DestroyBubble();
        DestroyFx();
        velocity = Vector3.zero;
        ResetHands();
        yVel = 0f;
        state = State.None;
    }

    // ------------------------------------------------------------------ riding

    void TickRiding(float dt)
    {
        // --- push (per hand; one or two hands; stroke or hold-to-thrust) ---
        // Hand velocity / position come in TRACKING space (m/s per second, meters): rotate them into world space with it.
        Transform space = trackingSpace != null ? trackingSpace : transform;
        bool allowed = !TaskActive();
        bool holdToThrust = pushMode == PushMode.HoldToThrust;
        float a = 1f - Mathf.Exp(-dt / Mathf.Max(0.0001f, handSmoothing));

        rawHandSpeed = 0f;
        for (int h = 0; h < 2; h++)
            if (input.GetGrip(h)) rawHandSpeed = Mathf.Max(rawHandSpeed, input.GetHandVelocity(h).magnitude);
        derivedHandSpeed = input.HandSpeedDerived;

        pushActive = false;
        Vector3 sumAccel = Vector3.zero, bestAccel = Vector3.zero;
        float bestMag = -1f;
        int bestHand = -1;
        for (int h = 0; h < 2; h++)
        {
            HandPush hp = hands[h];
            if (!input.GetGrip(h) || !allowed) { hp.Reset(); continue; }

            Vector3 handPos = input.GetHandPosition(h);
            if (!hp.hadGrip)
            {
                // Grip just started (or the task just ended): this is the reference point for hold-to-thrust.
                hp.hadGrip = true;
                hp.gripStart = handPos;
                hp.filtered = Vector3.zero;
            }

            Vector3 accel = Vector3.zero;
            if (!holdToThrust)
            {
                // Stroke: a push starts above pushStartSpeed and lasts until the hand is slower than handDeadzone.
                Vector3 hv = space.TransformDirection(input.GetHandVelocity(h));
                hv.y = 0f;
                hp.filtered = Vector3.Lerp(hp.filtered, hv, a);
                float sp = hp.filtered.magnitude;
                hp.speed = sp;
                hp.offset = 0f;
                if (!hp.active && sp > Mathf.Max(pushStartSpeed, handDeadzone)) { hp.active = true; OnPushStarted(); }
                else if (hp.active && sp <= handDeadzone) hp.active = false;
                if (hp.active)
                {
                    // Opposite to the hand; ADDED to the velocity (momentum blending), capped by 'acceleration'.
                    Vector3 dir = -hp.filtered / Mathf.Max(sp, 1e-4f);
                    accel = dir * Mathf.Min((sp - handDeadzone) * pushGain, acceleration);
                }
            }
            else
            {
                // Hold-to-thrust: offset of the hand from the grip start gives thrust opposite to the offset.
                Vector3 d = space.TransformDirection(handPos - hp.gripStart);
                d.y = 0f;
                float mag = d.magnitude;
                hp.offset = mag;
                hp.speed = 0f;
                float eff = Mathf.Clamp(mag - thrustDeadzone, 0f, Mathf.Max(0.01f, thrustMaxOffset - thrustDeadzone));
                bool nowActive = eff > 0f;
                if (nowActive && !hp.active) OnPushStarted();
                hp.active = nowActive;
                if (nowActive) accel = (-d / mag) * Mathf.Min(eff * thrustGain, thrustMaxAccel);
            }

            hp.accel = accel;
            if (hp.active) pushActive = true;
            sumAccel += accel;
            if (accel.magnitude > bestMag) { bestMag = accel.magnitude; bestAccel = accel; bestHand = h; }
        }
        worldHandSpeed = bestHand >= 0 ? hands[bestHand].speed : 0f;

        // Two hands: both pushes add up. One hand: only the stronger push counts.
        Vector3 pushAccel = twoHandPush ? sumAccel : bestAccel;
        velocity += pushAccel * dt;

        if (logPushes && pushActive)
        {
            pushLogTimer -= dt;
            if (pushLogTimer <= 0f)
            {
                pushLogTimer = 0.5f;
                if (holdToThrust)
                    Debug.Log($"[BubbleRide] thrust: hand offset L {hands[0].offset:F2} / R {hands[1].offset:F2} m (deadzone {thrustDeadzone:F2}, max {thrustMaxOffset:F2}) " +
                              $"-> accel {pushAccel.magnitude:F1} m/s^2 | bubble {velocity.magnitude:F1} m/s | hands {(twoHandPush ? "two" : "one")}");
                else
                    Debug.Log($"[BubbleRide] push: raw hand {rawHandSpeed:F2} m/s (OVR velocity, tracking space) | derived {derivedHandSpeed:F2} m/s (position delta) | " +
                              $"filtered world {worldHandSpeed:F2} m/s -> accel {pushAccel.magnitude:F1} m/s^2 | bubble {velocity.magnitude:F1} m/s | hands {(twoHandPush ? "two" : "one")}");
            }
        }

        // Look-to-steer: turn the velocity direction toward the horizontal head direction. The speed stays the same.
        if (lookSteerDegPerSec > 0f)
        {
            Vector3 flat = new Vector3(velocity.x, 0f, velocity.z);
            float spd = flat.magnitude;
            if (spd > steerMinSpeed)
            {
                Vector3 look = Vector3.ProjectOnPlane(hmd.forward, Vector3.up);
                if (look.sqrMagnitude > 1e-4f)
                {
                    look.Normalize();
                    if (Vector3.Angle(flat, look) <= steerMaxAngle)
                        velocity = Vector3.RotateTowards(flat, look * spd, lookSteerDegPerSec * Mathf.Deg2Rad * dt, 0f);
                }
            }
        }

        velocity *= Mathf.Exp(-damping * dt);   // soft glide, always on
        velocity.y = 0f;
        velocity = Vector3.ClampMagnitude(velocity, maxSpeed);

        // --- move + follow terrain ---
        Vector3 pos = transform.position + velocity * dt;

        float g = SampleGroundOrLast(pos.x, pos.z, pos.y);
        if (lookAheadTime > 0f && velocity.sqrMagnitude > 0.01f)
        {
            Vector3 ahead = pos + velocity * lookAheadTime;
            if (SampleGround(ahead.x, ahead.z, pos.y, out float gAhead)) g = Mathf.Max(g, gAhead);
        }
        float targetY = g + feetOffset + hoverHeight;
        pos.y = Mathf.SmoothDamp(pos.y, targetY, ref yVel, heightSmoothTime, Mathf.Infinity, dt);
        transform.position = pos;
    }

    void ResetHands()
    {
        for (int i = 0; i < hands.Length; i++) hands[i].Reset();
        pushActive = false;
    }

    void OnPushStarted()
    {
        pushLogTimer = 0f;
        if (Time.unscaledTime - lastHapticTime > 0.15f)
        {
            lastHapticTime = Time.unscaledTime;
            input.PulseHaptics(hapticAmplitude, hapticDuration);
        }
        // Sanity check of the hand velocity units / space: both numbers must be in the same ballpark.
        if (logPushes && rawHandSpeed > 0.2f && derivedHandSpeed > 0.2f)
        {
            float ratio = rawHandSpeed / derivedHandSpeed;
            if (ratio > 2f || ratio < 0.5f)
                Debug.LogWarning($"[BubbleRide] raw hand speed ({rawHandSpeed:F2}) and derived hand speed ({derivedHandSpeed:F2}) differ by more than 2x - check units.");
        }
    }

    // ------------------------------------------------------------------ in-headset tuning

    void BuildTuneParams()
    {
        tuneParams.Clear();
        // Pages of two values each: stick up/down changes the first, left/right the second.
        tuneParams.Add(new TuneParam { name = "pushGain", get = () => pushGain, set = v => pushGain = v, step = 0.5f, min = 0.5f, max = 40f, format = "F2" });
        tuneParams.Add(new TuneParam { name = "damping", get = () => damping, set = v => damping = v, step = 0.05f, min = 0.02f, max = 5f, format = "F2" });
        tuneParams.Add(new TuneParam { name = "acceleration", get = () => acceleration, set = v => acceleration = v, step = 1f, min = 1f, max = 60f, format = "F1" });
        tuneParams.Add(new TuneParam { name = "maxSpeed", get = () => maxSpeed, set = v => maxSpeed = v, step = 0.5f, min = 1f, max = 15f, format = "F1" });
        tuneParams.Add(new TuneParam { name = "snapTurn deg", get = () => turn.snapTurnDegrees, set = v => turn.snapTurnDegrees = v, step = 5f, min = 5f, max = 90f, format = "F0" });
        tuneParams.Add(new TuneParam { name = "turn fade str", get = () => turn.fadeStrength, set = v => turn.fadeStrength = v, step = 0.1f, min = 0f, max = 1f, format = "F1" });
        tuneParams.Add(new TuneParam { name = "turn fade s", get = () => turn.fadeSeconds, set = v => turn.fadeSeconds = v, step = 0.05f, min = 0.05f, max = 1f, format = "F2" });
        tuneParams.Add(new TuneParam { name = "pushStartSpeed", get = () => pushStartSpeed, set = v => pushStartSpeed = v, step = 0.05f, min = 0.03f, max = 1f, format = "F2" });
        // push modes (also: click the right stick to switch stroke <-> hold)
        tuneParams.Add(new TuneParam { name = "push mode", get = () => (float)(int)pushMode, set = v => pushMode = (PushMode)Mathf.RoundToInt(v), step = 1f, min = 0f, max = 1f, format = "F0", labels = new[] { "stroke", "hold-to-thrust" } });
        tuneParams.Add(new TuneParam { name = "two hands", get = () => twoHandPush ? 1f : 0f, set = v => twoHandPush = v > 0.5f, step = 1f, min = 0f, max = 1f, format = "F0", labels = new[] { "off", "on" } });
        tuneParams.Add(new TuneParam { name = "steer deg/s", get = () => lookSteerDegPerSec, set = v => lookSteerDegPerSec = v, step = 5f, min = 0f, max = 120f, format = "F0" });
        tuneParams.Add(new TuneParam { name = "steer max angle", get = () => steerMaxAngle, set = v => steerMaxAngle = v, step = 10f, min = 30f, max = 180f, format = "F0" });
        tuneParams.Add(new TuneParam { name = "thrustGain", get = () => thrustGain, set = v => thrustGain = v, step = 2f, min = 1f, max = 100f, format = "F0" });
        tuneParams.Add(new TuneParam { name = "thrust max accel", get = () => thrustMaxAccel, set = v => thrustMaxAccel = v, step = 1f, min = 1f, max = 20f, format = "F1" });
        tuneParams.Add(new TuneParam { name = "thrust deadzone m", get = () => thrustDeadzone, set = v => thrustDeadzone = v, step = 0.01f, min = 0f, max = 0.2f, format = "F2" });
        tuneParams.Add(new TuneParam { name = "thrust max offset m", get = () => thrustMaxOffset, set = v => thrustMaxOffset = v, step = 0.05f, min = 0.1f, max = 0.6f, format = "F2" });
        tunePage = Mathf.Clamp(tunePage, 0, TunePageCount - 1);
    }

    int TunePageCount => Mathf.Max(1, tuneParams.Count / 2);

    TuneParam TuneUpDown => tuneParams[tunePage * 2];
    TuneParam TuneLeftRight => tuneParams[tunePage * 2 + 1];

    void TickTuning(float dt)
    {
        if (input.PanelTogglePressed && panel != null) panel.Visible = !panel.Visible;
        if (input.ModeTogglePressed)
        {
            pushMode = pushMode == PushMode.Stroke ? PushMode.HoldToThrust : PushMode.Stroke;
            ResetHands();
            input.PulseHaptics(hapticAmplitude, hapticDuration * 2f);
            LogTuning("mode switched");
        }
        if (tuneParams.Count < 2) return;
        if (input.TunePagePressed)
        {
            tunePage = (tunePage + 1) % TunePageCount;
            Debug.Log($"[BubbleRide] tuning page {tunePage + 1}/{TunePageCount}: up/down = {TuneUpDown.name}, left/right = {TuneLeftRight.name}");
        }
        if (!enableTuning) return;

        Vector2 t = input.TuneAxis;
        bool active = Mathf.Abs(t.x) > 0.6f || Mathf.Abs(t.y) > 0.6f;
        if (!active) { tuneRepeatTimer = 0f; return; }
        tuneRepeatTimer -= dt;
        if (tuneRepeatTimer > 0f) return;
        tuneRepeatTimer = Mathf.Max(0.05f, tuneRepeatSeconds);

        bool vertical = Mathf.Abs(t.y) >= Mathf.Abs(t.x);
        TuneParam p = vertical ? TuneUpDown : TuneLeftRight;
        float sign = Mathf.Sign(vertical ? t.y : t.x);
        p.set(Mathf.Round(Mathf.Clamp(p.get() + sign * p.step, p.min, p.max) * 1000f) / 1000f);
        LogTuning("tuning");
    }

    void LogTuning(string why)
    {
        Debug.Log($"[BubbleRide] {why}: pushMode={pushMode} twoHandPush={twoHandPush} lookSteerDegPerSec={lookSteerDegPerSec:F0} steerMaxAngle={steerMaxAngle:F0} | " +
                  $"pushGain={pushGain:F2} damping={damping:F2} acceleration={acceleration:F1} " +
                  $"maxSpeed={maxSpeed:F1} handDeadzone={handDeadzone:F3} pushStartSpeed={pushStartSpeed:F2} " +
                  $"| thrustGain={thrustGain:F0} thrustMaxAccel={thrustMaxAccel:F1} thrustDeadzone={thrustDeadzone:F2} thrustMaxOffset={thrustMaxOffset:F2} " +
                  (turn != null ? $"| BubbleTurnComfort: snapTurnDegrees={turn.snapTurnDegrees:F0} fadeStrength={turn.fadeStrength:F1} fadeSeconds={turn.fadeSeconds:F2} " : "") +
                  "(copy into the Inspector)");
    }

    string TunePageText()
    {
        if (tuneParams.Count < 2) return "";
        TuneParam ud = TuneUpDown, lr = TuneLeftRight;
        return $"page {tunePage + 1}/{TunePageCount} (click left stick)\n" +
               $"up/down {ud.name}: {ud.Show()}\n" +
               $"left/right {lr.name}: {lr.Show()}\n";
    }

    void UpdatePanel()
    {
        if (panel == null || !panel.Visible) return;
        panelUpdateTimer -= Time.unscaledDeltaTime;
        if (panelUpdateTimer > 0f) return;
        panelUpdateTimer = 0.1f;
        bool hold = pushMode == PushMode.HoldToThrust;
        panel.SetText(
            $"MODE: {(hold ? "HOLD-TO-THRUST" : "STROKE")} (click right stick)\n" +
            $"hands: {(twoHandPush ? "two (add up)" : "one (stronger)")}   steer {lookSteerDegPerSec:F0} deg/s\n" +
            (hold ? $"hand offset L {hands[0].offset:F2}  R {hands[1].offset:F2} m\n"
                  : $"hand raw {rawHandSpeed:F2}  derived {derivedHandSpeed:F2} m/s\n") +
            $"{state}{(pushActive ? " PUSH" : "")}  bubble {velocity.magnitude:F1}/{maxSpeed:F1} m/s\n" +
            $"pushGain {pushGain:F2}  damping {damping:F2}  accel {acceleration:F1}\n" +
            TunePageText() +
            "X: hide panel");
    }

    void DestroyPanel()
    {
        if (panel != null) panel.Destroy();
        panel = null;
    }

    void OnApplicationQuit()
    {
        if (initialized) LogTuning("final values");
    }

    void TickLanding(float dt)
    {
        Vector3 pos = transform.position;
        float g = SampleGroundOrLast(pos.x, pos.z, pos.y);
        float targetY = g + feetOffset;
        pos.y = Mathf.SmoothDamp(pos.y, targetY, ref yVel, landingTime, Mathf.Infinity, dt);
        transform.position = pos;
        if (Mathf.Abs(pos.y - targetY) < 0.01f)
        {
            pos.y = targetY;
            transform.position = pos;
            yVel = 0f;
            state = State.None;
        }
    }

    // ------------------------------------------------------------------ ground

    float SampleGroundOrLast(float x, float z, float refY)
    {
        if (SampleGround(x, z, refY, out float g, out Collider col))
        {
            lastGroundY = g;
            if (col != lastGroundCollider)
            {
                lastGroundCollider = col;
                groundHit = DescribeCollider(col);
                if (keyboardMode) Debug.Log($"[BubbleRide] ground y {g:F2} from {groundHit}");
            }
        }
        groundY = lastGroundY;
        return lastGroundY;
    }

    bool SampleGround(float x, float z, float refY, out float ground)
    {
        return SampleGround(x, z, refY, out ground, out _);
    }

    bool SampleGround(float x, float z, float refY, out float ground, out Collider hitCollider)
    {
        Vector3 origin = new Vector3(x, refY + rayStartHeight, z);
        int n = Physics.RaycastNonAlloc(origin, Vector3.down, hitBuf, rayStartHeight + rayLength,
                                        groundLayers, QueryTriggerInteraction.Ignore);
        float best = float.PositiveInfinity;
        ground = 0f;
        hitCollider = null;
        bool found = false;
        for (int i = 0; i < n; i++)
        {
            RaycastHit h = hitBuf[i];
            if (h.distance >= best) continue;
            if (h.collider.transform.IsChildOf(transform)) continue;
            if (HasIgnoredTag(h.collider)) continue;
            best = h.distance;
            ground = h.point.y;
            hitCollider = h.collider;
            found = true;
        }
        return found;
    }

    static string DescribeCollider(Collider c)
    {
        if (c == null) return "(none)";
        string path = c.name;
        Transform t = c.transform.parent;
        for (int i = 0; i < 3 && t != null; i++, t = t.parent) path = t.name + "/" + path;
        return $"{path} [{c.GetType().Name}, layer {LayerMask.LayerToName(c.gameObject.layer)}]";
    }

    /// <summary>
    /// Right-click the BubbleRide component header in Play mode -> "Log Ground Hits At Rig".
    /// Lists every collider the downward ground ray passes through at the rig position, nearest first.
    /// </summary>
    [ContextMenu("Log Ground Hits At Rig")]
    public void LogGroundHitsAtRig()
    {
        Vector3 p = transform.position;
        Vector3 origin = new Vector3(p.x, p.y + rayStartHeight, p.z);
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, rayStartHeight + rayLength, groundLayers,
                                               QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        var sb = new StringBuilder($"[BubbleRide] ray from {origin:F2} straight down, {hits.Length} hit(s):\n");
        foreach (RaycastHit h in hits)
        {
            string note = h.collider.transform.IsChildOf(transform) ? " (own rig, ignored)"
                        : HasIgnoredTag(h.collider) ? " (ignored tag)" : "";
            sb.AppendLine($"  y {h.point.y:F3}  {DescribeCollider(h.collider)}{note}");
        }
        Debug.Log(sb.ToString());
    }

    bool HasIgnoredTag(Collider c)
    {
        for (int i = 0; i < ignoredGroundTags.Length; i++)
        {
            if (!string.IsNullOrEmpty(ignoredGroundTags[i]) && c.CompareTag(ignoredGroundTags[i])) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ helpers

    bool TaskActive()
    {
        // Read-only: freeze pushing while an object-interaction trial runs (object spawned) or its countdown is on.
        if (grab != null && grab.IsBusy) return true;
        return selectionTaskMeasure != null &&
               (selectionTaskMeasure.objectT != null || selectionTaskMeasure.isCountdown);
    }

    float HorizontalDistanceToBubble()
    {
        Vector3 d = hmd.position - bubbleAnchor;
        d.y = 0f;
        return d.magnitude;
    }

    /// <summary>
    /// Keyboard test mode has no hand colliders, so the two MyGrab triggers are simulated here with the same calls MyGrab makes:
    /// TaskStart box -> StartOneTask(), Done box -> EndOneTask(). Only public members of SelectionTaskMeasure are used.
    /// </summary>
    void TickKeyboardTaskKeys()
    {
#if ENABLE_LEGACY_INPUT_MANAGER
        if (selectionTaskMeasure == null) return;
        if (Input.GetKeyDown(taskStartKey))
        {
            bool panelUp = selectionTaskMeasure.taskStartPanel != null && selectionTaskMeasure.taskStartPanel.activeInHierarchy;
            if (panelUp && !selectionTaskMeasure.isCountdown && selectionTaskMeasure.objectT == null)
            {
                selectionTaskMeasure.isTaskStart = true;
                selectionTaskMeasure.StartOneTask();
            }
            else Debug.Log("[BubbleRide] T ignored: the start panel is not shown, a countdown is running, or a trial is already active.");
        }
        if (Input.GetKeyDown(taskEndKey))
        {
            if (selectionTaskMeasure.objectT != null)
            {
                selectionTaskMeasure.isTaskStart = false;
                selectionTaskMeasure.EndOneTask();
            }
            else Debug.Log("[BubbleRide] G ignored: no trial is running.");
        }
#endif
    }

    void TickKeyboardTurn(float dt)
    {
#if ENABLE_LEGACY_INPUT_MANAGER
        float dir = 0f;
        if (Input.GetKey(turnLeftKey)) dir -= 1f;
        if (Input.GetKey(turnRightKey)) dir += 1f;
        if (dir != 0f) transform.Rotate(0f, dir * turnSpeedDegPerSec * dt, 0f, Space.World);
#endif
    }

    // ------------------------------------------------------------------ visuals

    void LateUpdate()
    {
        UpdateTestEyeHeight();
        PlaceBubbleVisual();
        UpdatePanel();
    }

    void FindTrackingSpace()
    {
        if (trackingSpace != null) return;
        OVRCameraRig rig = GetComponentInChildren<OVRCameraRig>(true);
        if (rig != null) trackingSpace = rig.trackingSpace;
        if (trackingSpace == null) trackingSpace = transform.Find("OVRCameraRig/TrackingSpace");
        if (trackingSpace == null) trackingSpace = FindDeep(transform, "TrackingSpace");
    }

    static Transform FindDeep(Transform root, string childName)
    {
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == childName) return t;
        return null;
    }

    /// <summary>
    /// Keyboard test mode only: simulate eye height by lifting the TrackingSpace child of the OVRCameraRig
    /// (after the rig has updated its anchors). The rig root and the capsule collider are never touched.
    /// With a real headset (or when the mode is off) the original position is restored and left alone.
    /// </summary>
    void UpdateTestEyeHeight()
    {
        if (!initialized) return;
        if (trackingSpace == null) FindTrackingSpace();
        if (trackingSpace == null) return;

        if (keyboardMode)
        {
            if (!eyeOffsetApplied)
            {
                trackingSpaceOriginalLocalPos = trackingSpace.localPosition;
                eyeOffsetApplied = true;
            }
            Vector3 lp = trackingSpace.localPosition;
            lp.y = testEyeHeight;
            trackingSpace.localPosition = lp;
        }
        else
        {
            RestoreTrackingSpace();
        }
    }

    void RestoreTrackingSpace()
    {
        if (eyeOffsetApplied && trackingSpace != null) trackingSpace.localPosition = trackingSpaceOriginalLocalPos;
        eyeOffsetApplied = false;
    }

    void PlaceBubbleVisual()
    {
        if (bubble == null) return;
        if (state == State.Riding)
        {
            Vector3 head = hmd.position;
            bubble.transform.position = new Vector3(head.x, transform.position.y + bubbleCenterHeight, head.z);
        }
        else
        {
            float bob = state == State.Spawned ? Mathf.Sin(bobTime * 2f) * bobAmplitude : 0f;
            bubble.transform.position = bubbleAnchor + Vector3.up * (bubbleCenterHeight + bob);
        }
    }

    GameObject CreateSphere(string objName, out Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = objName;
        // Visual only: remove the collider immediately so it can never raise trigger events on the rig.
        Collider c = go.GetComponent<Collider>();
        if (c != null) DestroyImmediate(c);
        mat = MakeMaterial();
        go.GetComponent<Renderer>().sharedMaterial = mat;
        return go;
    }

    Material MakeMaterial()
    {
        Material m = bubbleMaterial != null ? new Material(bubbleMaterial) : CreateBubbleMaterial(bubbleShader);
        SetBubbleColors(m, 1f);
        return m;
    }

    /// <summary>Two-sided bubble material (built-in render pipeline) with fallbacks. Shared with BubbleGrab.</summary>
    public static Material CreateBubbleMaterial(Shader preferred)
    {
        Shader sh = preferred;
        if (sh == null) sh = Shader.Find("BubbleRide/Bubble");
        if (sh == null)
        {
            Debug.LogWarning("[BubbleRide] Shader 'BubbleRide/Bubble' not found; using a fallback shader.");
            sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
        }
        if (sh == null) sh = Shader.Find("Sprites/Default");
        return new Material(sh);
    }

    void SetBubbleColors(Material m, float fade)
    {
        ApplyBubbleColors(m, bubbleColor, bubbleRimColor, fade);
    }

    /// <summary>Sets body/rim colours (alpha scaled by fade) on whichever shader the material uses.</summary>
    public static void ApplyBubbleColors(Material m, Color bodyColor, Color rimColor, float fade)
    {
        Color body = bodyColor; body.a *= fade;
        Color rim = rimColor; rim.a *= fade;
        if (m.HasProperty("_RimColor"))
        {
            m.SetColor("_Color", body);
            m.SetColor("_RimColor", rim);
        }
        else if (m.HasProperty("_TintColor"))
        {
            // particle shaders double the tint; use the stronger of body/rim alpha so the fallback is visible
            m.SetColor("_TintColor", new Color(body.r * 0.5f, body.g * 0.5f, body.b * 0.5f, Mathf.Max(body.a, rim.a * 0.5f) * 0.5f));
        }
        else if (m.HasProperty("_Color"))
        {
            body.a = Mathf.Max(body.a, rim.a * 0.5f);
            m.SetColor("_Color", body);
        }
    }

    void StartPopFx()
    {
        DestroyFx();
        if (bubble == null) return;
        fx = CreateSphere("BubbleRide_Pop", out fxMat);
        fx.transform.position = bubble.transform.position;
        fx.transform.localScale = bubble.transform.localScale;
        fxTimer = 0f;
    }

    void TickPopFx(float dt)
    {
        if (fx == null) return;
        fxTimer += dt;
        float t = Mathf.Clamp01(fxTimer / Mathf.Max(0.01f, popDuration));
        fx.transform.localScale = Vector3.one * bubbleDiameter * (1f + 0.3f * t);
        SetBubbleColors(fxMat, 1f - t);
        if (t >= 1f) DestroyFx();
    }

    void DestroyBubble()
    {
        if (bubble != null) Destroy(bubble);
        if (bubbleMat != null) Destroy(bubbleMat);
        bubble = null;
        bubbleMat = null;
    }

    void DestroyFx()
    {
        if (fx != null) Destroy(fx);
        if (fxMat != null) Destroy(fxMat);
        fx = null;
        fxMat = null;
    }

    void OnDisable()
    {
        RestoreTrackingSpace();
        DestroyPanel();
        if (grab != null) grab.ResetState();
        DestroyBubble();
        DestroyFx();
        state = State.None;
    }

    // ------------------------------------------------------------------ editor test HUD

    GameObject[] initiatorCache = new GameObject[0];
    float initiatorCacheTime = -10f;
    string initiatorText = "no active initiator";

    void UpdateInitiatorText()
    {
        if (Time.unscaledTime - initiatorCacheTime > 0.25f)
        {
            initiatorCacheTime = Time.unscaledTime;
            initiatorCache = GameObject.FindGameObjectsWithTag("objectInteractionTask"); // active objects only
        }
        Collider best = null;
        float bestDist = float.PositiveInfinity;
        Vector3 rig = transform.position;
        foreach (GameObject go in initiatorCache)
        {
            if (go == null || !go.activeInHierarchy) continue;
            Collider c = go.GetComponent<Collider>();
            if (c == null) continue;
            Vector3 d = go.transform.position - rig;
            d.y = 0f;
            if (d.magnitude < bestDist) { bestDist = d.magnitude; best = c; }
        }
        if (best == null) { initiatorText = "no active initiator"; return; }

        bool inside = false;
        float reach = 0f;
        if (best is CapsuleCollider cc)
            reach = cc.radius * Mathf.Max(Mathf.Abs(cc.transform.lossyScale.x), Mathf.Abs(cc.transform.lossyScale.z));
        if (body != null)
        {
            inside = Physics.ComputePenetration(body, body.transform.position, body.transform.rotation,
                                                best, best.transform.position, best.transform.rotation,
                                                out _, out _);
        }
        initiatorText = $"{best.name}  {bestDist:F1} m away (trigger radius {reach:F1} m + player {(body != null ? body.radius : 0f):F1} m)  " +
                        (inside ? "INSIDE trigger" : "outside");
    }

    string CameraHeightText()
    {
        Camera cam = Camera.main;
        string main = cam != null ? $"main camera {cam.transform.position.y:F2} ({cam.transform.position.y - groundY:F2} above ground)" : "no main camera";
        string eye = hmd != null ? $"hmd {hmd.position.y:F2}" : "no hmd";
        return $"{main}, {eye}";
    }

    void OnGUI()
    {
        if (!keyboardMode || !showKeyboardHud) return;
        UpdateInitiatorText();
        var style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 13 };
        string text =
            "BUBBLE RIDE (editor test mode)\n" +
            $"state: {state}   speed: {velocity.magnitude:F1} m/s   ground y: {groundY:F2}\n" +
            $"ground hit: {groundHit}\n" +
            $"nearest initiator: {initiatorText}\n" +
            $"mode {pushMode} (M)  two hands {twoHandPush}  steer {lookSteerDegPerSec:F0} deg/s   bubble {velocity.magnitude:F1} m/s   tuning: {(tuneParams.Count >= 2 ? $"{TuneUpDown.name} {TuneUpDown.Show()} (= / -),  {TuneLeftRight.name} {TuneLeftRight.Show()} (. / ,),  / = next page" : "")}\n" +
            (grab != null ? $"object bubble: {grab.CurrentState}   target hovered: {grab.HasTarget}   trial running: {grab.TrialRunning}\n" : "") +
            $"camera y: {CameraHeightText()}   tracking space local y: {(trackingSpace != null ? trackingSpace.localPosition.y.ToString("F2") : "n/a")}\n" +
            $"{blowKey}: blow = right trigger (spawn ride bubble, or trap the T during a trial)\n" +
            $"{boardKey}: board the bubble (grip)\n" +
            $"{forwardKey}/{leftKey}/{backKey}/{rightKey}: one push stroke per press (bubble moves forward/left/back/right); in hold mode (M): held = thrust\n" +
            $"{taskStartKey}: start trial (while the start panel shows)   {taskEndKey}: end trial\n" +
            "Right mouse (hold): grip - board, then move the mouse to push\n" +
            $"{popKey}: pop (A button; pops the object bubble first)   {respawnKey}: respawn (B/Y)\n" +
            "Virtual right hand (object task): I/K fwd/back  J/L left/right  U/O up/down;  hold Shift: I/K pitch  J/L yaw  U/O roll\n" +
            $"{turnLeftKey}/{turnRightKey}: turn head (smooth, editor only)   Z / C: snap turn left / right with vignette";
        GUI.Box(new Rect(10, 10, 940, 310), text, style);
    }

    // ------------------------------------------------------------------ coin clearance check

    /// <summary>
    /// Right-click the BubbleRide component header in Play mode -> "Log Coin Clearance".
    /// Computes, for every coin box collider (also inactive ones), which hoverHeight values still let the
    /// player capsule touch it, and logs the range that works for all coins and the coins that fail with the current value.
    /// </summary>
    [ContextMenu("Log Coin Clearance")]
    public void LogCoinClearance()
    {
        CapsuleCollider cap = body != null ? body : GetComponent<CapsuleCollider>();
        if (cap == null) { Debug.LogWarning("[BubbleRide] No CapsuleCollider on the rig."); return; }

        float scaleY = Mathf.Abs(transform.lossyScale.y);
        float half = Mathf.Max(cap.height * scaleY * 0.5f, cap.radius * scaleY);
        float capLow = cap.center.y * scaleY - half;   // capsule bottom relative to rig origin
        float capHigh = cap.center.y * scaleY + half;  // capsule top relative to rig origin

        BoxCollider[] boxes = FindObjectsByType<BoxCollider>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        float needMin = float.NegativeInfinity;   // hover must be >= this for every coin
        float needMax = float.PositiveInfinity;   // hover must be <= this for every coin
        int coins = 0, failing = 0, noGround = 0;
        var sb = new StringBuilder();
        foreach (BoxCollider b in boxes)
        {
            if (!b.CompareTag("coin")) continue;
            coins++;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.center + Vector3.Scale(b.size * 0.5f,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                float y = b.transform.TransformPoint(corner).y;
                minY = Mathf.Min(minY, y);
                maxY = Mathf.Max(maxY, y);
            }
            Vector3 p = b.transform.position;
            if (!SampleGround(p.x, p.z, maxY, out float g)) { noGround++; continue; }
            // capsule touches the coin (vertically) when rigY+capHigh >= minY and rigY+capLow <= maxY
            float lo = minY - capHigh - (g + feetOffset);
            float hi = maxY - capLow - (g + feetOffset);
            needMin = Mathf.Max(needMin, lo);
            needMax = Mathf.Min(needMax, hi);
            if (hoverHeight < lo || hoverHeight > hi)
            {
                failing++;
                if (failing <= 15) sb.AppendLine($"  {b.transform.root.name}/{b.name} @ {p:F1}: needs hover {lo:F2}..{hi:F2}");
            }
        }
        Debug.Log($"[BubbleRide] {coins} coins checked ({noGround} without ground below). " +
                  $"Hover range that touches every coin: {needMin:F2} .. {needMax:F2} m. " +
                  $"Current hoverHeight {hoverHeight:F2} fails {failing} coin(s).\n{sb}");
    }
}
