using UnityEngine;

/// <summary>
/// Input abstraction for the Bubble Ride technique, so the same logic runs with
/// Quest controllers (OVRInput) or with keyboard + mouse in the Unity editor.
/// </summary>
public interface IBubbleInput
{
    /// <summary>Right index trigger pressed this frame (spawn bubble).</summary>
    bool SpawnPressed { get; }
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
    /// <summary>Called once per frame before the properties are read.</summary>
    void Update(float deltaTime);
}

/// <summary>Real Quest controllers.</summary>
public class OvrBubbleInput : IBubbleInput
{
    readonly OVRInput.Controller left;
    readonly OVRInput.Controller right;

    public OvrBubbleInput(OVRInput.Controller left, OVRInput.Controller right)
    {
        this.left = left;
        this.right = right;
    }

    public bool SpawnPressed => OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, right);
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

    public void Update(float deltaTime)
    {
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
/// E = right trigger, Space or hold right mouse button = grip, mouse move = hand push,
/// W/A/S/D = one push stroke per key press, P = A button, R = B/Y respawn.
/// </summary>
public class KeyboardBubbleInput : IBubbleInput
{
    public KeyCode spawnKey = KeyCode.E;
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

    bool StrokeActive
    {
        get
        {
            for (int i = 0; i < strokeLeft.Length; i++) if (strokeLeft[i] > 0f) return true;
            return false;
        }
    }

#if ENABLE_LEGACY_INPUT_MANAGER
    public bool SpawnPressed => Input.GetKeyDown(spawnKey);
    public bool GripDown => Input.GetMouseButtonDown(1) || Input.GetKeyDown(boardKey);
    public bool GripHeld => Input.GetMouseButton(1) || StrokeActive;
    public bool PopPressed => Input.GetKeyDown(popKey);
    public bool RespawnHeld => Input.GetKey(respawnKey);
#else
    public bool SpawnPressed => false;
    public bool GripDown => false;
    public bool GripHeld => false;
    public bool PopPressed => false;
    public bool RespawnHeld => false;
#endif

    public Vector3 HandVelocity { get; private set; }

    public void Update(float deltaTime)
    {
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
    }
}
