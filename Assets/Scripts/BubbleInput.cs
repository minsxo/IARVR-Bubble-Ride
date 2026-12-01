using UnityEngine;

/// <summary>
/// "Blowing" as an abstract action. Today it is the right index trigger (controllers) or a key (editor test mode).
/// A microphone implementation can be added later without touching BubbleRide or BubbleGrab:
/// implement this interface and register a factory in <see cref="BlowSourceRegistry"/>
/// (for example from a [RuntimeInitializeOnLoadMethod] method).
/// </summary>
public interface IBlowSource
{
    /// <summary>True for one frame when a blow starts (spawn the ride bubble / trap an object).</summary>
    bool BlowPressed { get; }
    /// <summary>Blow strength in 0..1 (trigger value, key held = 1, microphone level, ...).</summary>
    float BlowStrength { get; }
    /// <summary>Called once per frame before the properties are read.</summary>
    void Update(float deltaTime);
}

/// <summary>Optional hook: when Create is set, its result replaces the trigger / key as the blow action.</summary>
public static class BlowSourceRegistry
{
    public static System.Func<IBlowSource> Create;
}

/// <summary>
/// Input abstraction for Bubble Ride and the object-task bubble, so the same logic runs with
/// Quest controllers (OVRInput) or with keyboard + mouse in the Unity editor.
/// </summary>
public interface IBubbleInput
{
    /// <summary>Blow action started this frame (right trigger / key / later: microphone).</summary>
    bool BlowPressed { get; }
    /// <summary>Blow strength 0..1.</summary>
    float BlowStrength { get; }
    /// <summary>Either grip pressed this frame (board bubble).</summary>
    bool GripDown { get; }
    /// <summary>Either grip currently held (push).</summary>
    bool GripHeld { get; }
    /// <summary>A button (right controller) pressed this frame (pop bubble).</summary>
    bool PopPressed { get; }
    /// <summary>B or Y held: the game mechanism respawns the player.</summary>
    bool RespawnHeld { get; }
    /// <summary>Velocity of the gripping hand in tracking space (m/s). Zero if no grip is held.</summary>
    Vector3 HandVelocity { get; }

    /// <summary>World pose of the right hand / controller (the pointer origin). False if unavailable.</summary>
    bool RightHandTracked { get; }
    Vector3 RightHandPosition { get; }
    Quaternion RightHandRotation { get; }

    /// <summary>Called once per frame before the properties are read.</summary>
    void Update(float deltaTime);
}

/// <summary>Real Quest controllers.</summary>
public class OvrBubbleInput : IBubbleInput
{
    readonly OVRInput.Controller left;
    readonly OVRInput.Controller right;
    readonly IBlowSource blowSource;

    /// <summary>Controller anchor of the right hand (OVRCameraRig). Set by BubbleRide.</summary>
    public Transform rightHandAnchor;

    public OvrBubbleInput(OVRInput.Controller left, OVRInput.Controller right)
    {
        this.left = left;
        this.right = right;
        blowSource = BlowSourceRegistry.Create != null ? BlowSourceRegistry.Create() : null;
    }

    public bool BlowPressed => blowSource != null
        ? blowSource.BlowPressed
        : OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, right);
    public float BlowStrength => blowSource != null
        ? blowSource.BlowStrength
        : OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, right);
    public bool GripDown =>
        OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger, left) ||
        OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger, right);
    public bool GripHeld =>
        OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, left) ||
        OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, right);
    // Button.One on the right controller is the A button.
    public bool PopPressed => OVRInput.GetDown(OVRInput.Button.One, right);
    // Same buttons as the game mechanism in LocomotionTechnique (B and Y).
    public bool RespawnHeld => OVRInput.Get(OVRInput.Button.Two) || OVRInput.Get(OVRInput.Button.Four);

    public Vector3 HandVelocity { get; private set; }

    public bool RightHandTracked => rightHandAnchor != null;
    public Vector3 RightHandPosition => rightHandAnchor != null ? rightHandAnchor.position : Vector3.zero;
    public Quaternion RightHandRotation => rightHandAnchor != null ? rightHandAnchor.rotation : Quaternion.identity;

    public void Update(float deltaTime)
    {
        if (blowSource != null) blowSource.Update(deltaTime);

        // If both grips are held, use the faster hand.
        Vector3 best = Vector3.zero;
        float bestSqr = -1f;
        if (OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, left))
        {
            Vector3 v = OVRInput.GetLocalControllerVelocity(left);
            best = v; bestSqr = v.sqrMagnitude;
        }
        if (OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, right))
        {
            Vector3 v = OVRInput.GetLocalControllerVelocity(right);
            if (v.sqrMagnitude > bestSqr) best = v;
        }
        HandVelocity = best;
    }
}

/// <summary>
/// Editor test mode (no headset needed).
/// E = blow (right trigger), Space or hold right mouse button = grip, mouse move = hand push,
/// W/A/S/D = one push stroke per key press, P = A button, R = B/Y respawn.
/// Virtual right hand (object task): I/K forward/back, J/L left/right, U/O up/down;
/// hold Shift for rotation: I/K pitch, J/L yaw, U/O roll.
/// </summary>
public class KeyboardBubbleInput : IBubbleInput
{
    public KeyCode blowKey = KeyCode.E;
    public KeyCode popKey = KeyCode.P;
    public KeyCode respawnKey = KeyCode.R;
    public KeyCode boardKey = KeyCode.Space;
    /// <summary>Bubble moves forward / back / left / right (the simulated hand pushes the opposite way).</summary>
    public KeyCode forwardKey = KeyCode.W;
    public KeyCode backKey = KeyCode.S;
    public KeyCode leftKey = KeyCode.A;
    public KeyCode rightKey = KeyCode.D;
    /// <summary>Meters of hand travel per mouse pixel.</summary>
    public float metersPerPixel = 0.003f;
    /// <summary>Peak simulated hand speed (m/s) of one key stroke.</summary>
    public float strokeHandSpeed = 1.5f;
    /// <summary>Duration (s) of one key stroke.</summary>
    public float strokeDuration = 0.3f;

    // ---- virtual right hand ----
    public KeyCode handForwardKey = KeyCode.I;
    public KeyCode handBackKey = KeyCode.K;
    public KeyCode handLeftKey = KeyCode.J;
    public KeyCode handRightKey = KeyCode.L;
    public KeyCode handUpKey = KeyCode.U;
    public KeyCode handDownKey = KeyCode.O;
    public KeyCode rotateModifierKey = KeyCode.LeftShift;
    public KeyCode rotateModifierKey2 = KeyCode.RightShift;
    public float handMoveSpeed = 0.6f;          // m/s
    public float handRotateSpeed = 90f;         // deg/s
    /// <summary>Resting position of the virtual hand relative to the head (head-yaw frame).</summary>
    public Vector3 handBaseOffset = new Vector3(0.25f, -0.35f, 0.3f);
    /// <summary>Head transform (camera); the virtual hand is placed relative to its position and yaw. Set by BubbleRide.</summary>
    public Transform head;

    Vector3 handOffset = Vector3.zero;     // user-adjusted offset (head-yaw frame)
    Vector3 handEuler = Vector3.zero;      // user-adjusted rotation (pitch, yaw, roll)
    Vector3 handPos;
    Quaternion handRot = Quaternion.identity;
    readonly IBlowSource blowSource;

    // remaining time of the stroke per direction: 0 = forward, 1 = back, 2 = left, 3 = right
    readonly float[] strokeLeft = new float[4];
    // hand direction (tracking space) that moves the bubble the given way = opposite of the bubble direction
    static readonly Vector3[] handDir =
    {
        Vector3.back,    // bubble forward
        Vector3.forward, // bubble back
        Vector3.right,   // bubble left
        Vector3.left,    // bubble right
    };

    public KeyboardBubbleInput()
    {
        blowSource = BlowSourceRegistry.Create != null ? BlowSourceRegistry.Create() : null;
    }

    bool StrokeActive
    {
        get
        {
            for (int i = 0; i < strokeLeft.Length; i++) if (strokeLeft[i] > 0f) return true;
            return false;
        }
    }

#if ENABLE_LEGACY_INPUT_MANAGER
    public bool BlowPressed => blowSource != null ? blowSource.BlowPressed : Input.GetKeyDown(blowKey);
    public float BlowStrength => blowSource != null ? blowSource.BlowStrength : (Input.GetKey(blowKey) ? 1f : 0f);
    public bool GripDown => Input.GetMouseButtonDown(1) || Input.GetKeyDown(boardKey);
    public bool GripHeld => Input.GetMouseButton(1) || StrokeActive;
    public bool PopPressed => Input.GetKeyDown(popKey);
    public bool RespawnHeld => Input.GetKey(respawnKey);
#else
    public bool BlowPressed => false;
    public float BlowStrength => 0f;
    public bool GripDown => false;
    public bool GripHeld => false;
    public bool PopPressed => false;
    public bool RespawnHeld => false;
#endif

    public Vector3 HandVelocity { get; private set; }

    public bool RightHandTracked => head != null;
    public Vector3 RightHandPosition => handPos;
    public Quaternion RightHandRotation => handRot;

    public void Update(float deltaTime)
    {
        if (blowSource != null) blowSource.Update(deltaTime);

        Vector3 v = Vector3.zero;
#if ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetMouseButton(1) && deltaTime > 0f)
        {
            // Mouse up = hand pushes forward (+z), mouse right = hand moves right (+x).
            float dx = Input.GetAxisRaw("Mouse X");
            float dy = Input.GetAxisRaw("Mouse Y");
            v += new Vector3(dx, 0f, dy) * (metersPerPixel / deltaTime);
        }

        // Each key press starts one stroke (a short half-sine hand movement), like one push of the hand.
        if (Input.GetKeyDown(forwardKey)) strokeLeft[0] = strokeDuration;
        if (Input.GetKeyDown(backKey)) strokeLeft[1] = strokeDuration;
        if (Input.GetKeyDown(leftKey)) strokeLeft[2] = strokeDuration;
        if (Input.GetKeyDown(rightKey)) strokeLeft[3] = strokeDuration;

        // Virtual right hand for the object task.
        float fwd = Axis(handForwardKey, handBackKey);
        float side = Axis(handRightKey, handLeftKey);
        float up = Axis(handUpKey, handDownKey);
        bool rotate = Input.GetKey(rotateModifierKey) || Input.GetKey(rotateModifierKey2);
        if (rotate)
        {
            handEuler.x += -fwd * handRotateSpeed * deltaTime;   // I = tilt up, K = tilt down
            handEuler.y += side * handRotateSpeed * deltaTime;   // L = yaw right, J = yaw left
            handEuler.z += -up * handRotateSpeed * deltaTime;    // U = roll left, O = roll right
        }
        else
        {
            handOffset += new Vector3(side, up, fwd) * (handMoveSpeed * deltaTime);
            handOffset = Vector3.ClampMagnitude(handOffset, 1.5f);
        }
#endif
        float dur = Mathf.Max(0.01f, strokeDuration);
        for (int i = 0; i < strokeLeft.Length; i++)
        {
            if (strokeLeft[i] <= 0f) continue;
            float t = Mathf.Clamp01(1f - strokeLeft[i] / dur);
            v += handDir[i] * (strokeHandSpeed * Mathf.Sin(Mathf.PI * t));
            strokeLeft[i] -= deltaTime;
        }
        HandVelocity = v;

        if (head != null)
        {
            Quaternion yaw = Quaternion.Euler(0f, head.eulerAngles.y, 0f);
            handPos = head.position + yaw * (handBaseOffset + handOffset);
            handRot = yaw * Quaternion.Euler(handEuler);
        }
    }

#if ENABLE_LEGACY_INPUT_MANAGER
    static float Axis(KeyCode positive, KeyCode negative)
    {
        float a = 0f;
        if (Input.GetKey(positive)) a += 1f;
        if (Input.GetKey(negative)) a -= 1f;
        return a;
    }
#endif
}
