using UnityEngine;

/// <summary>
/// Bubble interaction for the object-interaction task (replaces grabbing with MyGrab).
///
/// During a running trial (SelectionTaskMeasure.objectT exists) a ray from the right hand is shown. Blowing (right trigger /
/// key E, later the microphone) while the ray points at the T sends a small bubble to the object, which traps it. The bubble
/// then stays in front of the hand: hand movement moves the object, hand twist rotates it (scaled by rotationGain, about the
/// T's centre). A pops the bubble; the object stays exactly where it is and can be trapped again.
///
/// The object is driven by setting its transform each LateUpdate (no re-parenting), so its three-cube child order and the
/// objectT tags are never touched. Its rigidbody is set kinematic while held and restored on release.
/// Created and driven by BubbleRide (Initialize / Tick / HandleBlow / HandlePop).
/// </summary>
[DisallowMultipleComponent]
public class BubbleGrab : MonoBehaviour
{
    public enum State { Idle, Flying, Holding }

    [Header("Trap bubble")]
    [Tooltip("Diameter of the bubble around the trapped T (meters).")]
    public float trapBubbleDiameter = 0.7f;
    [Tooltip("Distance of the held bubble in front of the hand (meters).")]
    public float holdDistance = 0.35f;
    [Tooltip("Seconds the small bubble needs to fly from the hand to the object.")]
    public float flyTime = 0.25f;
    [Tooltip("Seconds the trapped object needs to float from where it was to the hand.")]
    public float attachTime = 0.25f;
    [Tooltip("Smoothing time (s) of the held bubble position. 0 = no smoothing.")]
    public float positionSmoothTime = 0.03f;
    [Tooltip("Seconds of the pop animation.")]
    public float popDuration = 0.2f;

    [Header("Rotation")]
    [Tooltip("Object rotation = hand twist * this. 1 = one to one.")]
    public float rotationGain = 1.5f;

    [Header("Selection (ray from the right hand)")]
    [Tooltip("Maximum selection distance (meters).")]
    public float selectRange = 4f;
    [Tooltip("Tolerance around the ray (meters) added to the object's own radius.")]
    public float selectRadius = 0.1f;
    [Tooltip("Approximate radius of the T around its centre (meters).")]
    public float objectSelectRadius = 0.3f;
    [Tooltip("The object is also selected when it is within this angle (degrees) of the ray.")]
    public float selectConeAngle = 10f;
    [Tooltip("Tilts the ray down/up relative to the controller (degrees) if the natural pointing direction differs.")]
    public float pointerPitchOffset = 0f;
    [Tooltip("Visible ray length when nothing is hovered (meters).")]
    public float rayVisualLength = 2f;
    public float rayWidth = 0.004f;
    public Color rayColor = new Color(1f, 1f, 1f, 0.6f);
    public Color rayHoverColor = new Color(0.4f, 1f, 0.5f, 0.95f);
    public Color rayHeldColor = new Color(0.6f, 0.9f, 1f, 0.35f);

    [Header("Look")]
    public Color bubbleBodyColor = new Color(0.7f, 1f, 0.8f, 0.14f);
    public Color bubbleRimColor = new Color(0.9f, 1f, 0.9f, 0.85f);
    [Tooltip("Fade factor of the preview bubble shown around a hovered object.")]
    [Range(0f, 1f)] public float hoverPreviewAlpha = 0.5f;

    [Header("MyGrab")]
    [Tooltip("Sets MyGrab.enableGrab = false on every MyGrab at start. Start/Done box touching is not affected.")]
    public bool disableMyGrabGrabbing = true;

    [Header("Editor test mode: virtual right hand")]
    [Tooltip("Keys: I/K forward/back, J/L left/right, U/O up/down; hold Shift for pitch/yaw/roll.")]
    public float kbMoveSpeed = 0.6f;
    public float kbRotateDegPerSec = 90f;
    [Tooltip("Resting position of the virtual hand relative to the head (head-yaw frame: x right, y up, z forward).")]
    public Vector3 kbHandOffset = new Vector3(0.25f, -0.35f, 0.3f);

    [Header("Debug (read only)")]
    [SerializeField] State state = State.Idle;
    [SerializeField] bool hovering;

    public State CurrentState => state;
    /// <summary>True while an object bubble is flying or holding (the ride push must stay frozen).</summary>
    public bool IsBusy => state != State.Idle;
    public bool HasTarget => hovering;
    public bool TrialRunning => task != null && task.objectT != null;

    BubbleRide ride;
    IBubbleInput input;
    SelectionTaskMeasure task;
    bool initialized;

    // visuals
    GameObject bubble;
    Material bubbleMat;
    GameObject hoverBubble;
    Material hoverMat;
    GameObject fx;
    Material fxMat;
    float fxTimer;
    LineRenderer ray;
    Material rayMat;

    // trapped object
    Transform root;
    Rigidbody rootRb;
    bool rbModified;
    bool rbWasKinematic;
    Vector3 pivotLocal;
    Quaternion capHandRot;
    Quaternion capObjRot;
    Vector3 trapCentre;
    Vector3 flyStart;
    float stateT;
    Vector3 bubbleCentre;
    Vector3 smoothVel;

    // pointer
    Vector3 pointerPos;
    Quaternion pointerRot = Quaternion.identity;
    bool hasPointer;
    Vector3 targetCentre;
    float targetDist;

    public void Initialize(BubbleRide rideRef, IBubbleInput inputRef, SelectionTaskMeasure taskRef)
    {
        ResetState();
        ride = rideRef;
        input = inputRef;
        task = taskRef;
        initialized = true;
        if (disableMyGrabGrabbing)
        {
            foreach (MyGrab g in FindObjectsByType<MyGrab>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                g.enableGrab = false;
        }
    }

    // ------------------------------------------------------------------ called by BubbleRide

    /// <summary>Per frame, after the input was updated: tracks the pointer, hover target and the flying bubble.</summary>
    public void Tick(float dt)
    {
        if (!initialized) return;

        if (input is KeyboardBubbleInput kb)
        {
            kb.handMoveSpeed = kbMoveSpeed;
            kb.handRotateSpeed = kbRotateDegPerSec;
            kb.handBaseOffset = kbHandOffset;
        }

        // The trial ended (object destroyed) or was replaced: drop the bubble; there is nothing left to hold.
        if (state != State.Idle && (task == null || task.objectT == null || task.objectT.transform != root))
            ReleaseObject(true);

        TickFx(dt);
        hasPointer = ReadPointer();

        hovering = false;
        if (state == State.Idle && TrialRunning && hasPointer) hovering = EvaluateTarget();

        if (state == State.Flying) TickFlying(dt);
    }

    /// <summary>
    /// Blow / right trigger. Returns true if it was consumed here (trap started, or already trapping/holding),
    /// so BubbleRide must not spawn a ride bubble.
    /// </summary>
    public bool HandleBlow()
    {
        if (!initialized || !TrialRunning) return false;
        if (state != State.Idle) return true;
        if (!hovering) return false;
        BeginTrap();
        return true;
    }

    /// <summary>A button. Returns true if an object bubble was popped (the object stays where it is).</summary>
    public bool HandlePop()
    {
        if (!initialized || state == State.Idle) return false;
        ReleaseObject(true);
        return true;
    }

    /// <summary>Drops everything without touching the object's pose (respawn, disable).</summary>
    public void ResetState()
    {
        ReleaseObject(false);
        DestroyFx();
        DestroyHover();
        if (ray != null) ray.enabled = false;
        hovering = false;
    }

    // ------------------------------------------------------------------ selection

    bool ReadPointer()
    {
        if (input == null || !input.RightHandTracked) return false;
        pointerPos = input.RightHandPosition;
        pointerRot = input.RightHandRotation * Quaternion.Euler(pointerPitchOffset, 0f, 0f);
        return true;
    }

    bool EvaluateTarget()
    {
        Vector3 c = ObjectCentre(task.objectT.transform);
        Vector3 dir = pointerRot * Vector3.forward;
        Vector3 to = c - pointerPos;
        float dist = to.magnitude;
        if (dist < 0.01f || dist > selectRange) return false;
        if (Vector3.Dot(dir, to) <= 0f) return false;
        float perp = Vector3.Cross(dir, to).magnitude;
        bool onRay = perp <= selectRadius + objectSelectRadius;
        bool inCone = Vector3.Angle(dir, to) <= selectConeAngle;
        if (!onRay && !inCone) return false;
        targetCentre = c;
        targetDist = dist;
        return true;
    }

    /// <summary>Mean world position of the object's child cubes (the T's centre).</summary>
    static Vector3 ObjectCentre(Transform objectRoot)
    {
        int n = objectRoot.childCount;
        if (n == 0) return objectRoot.position;
        Vector3 sum = Vector3.zero;
        for (int i = 0; i < n; i++) sum += objectRoot.GetChild(i).position;
        return sum / n;
    }

    // ------------------------------------------------------------------ trap / hold / release

    void BeginTrap()
    {
        root = task.objectT.transform;
        rootRb = root.GetComponent<Rigidbody>();
        trapCentre = ObjectCentre(root);
        flyStart = pointerPos;
        stateT = 0f;

        DestroyHover();
        DestroyBubble();
        bubble = MakeSphere("BubbleGrab_Bubble", bubbleBodyColor, bubbleRimColor, 1f, out bubbleMat);
        bubble.transform.position = flyStart;
        bubble.transform.localScale = Vector3.one * trapBubbleDiameter * 0.3f;
        state = State.Flying;
    }

    void TickFlying(float dt)
    {
        if (bubble == null || root == null) { ReleaseObject(false); return; }
        stateT += dt / Mathf.Max(0.01f, flyTime);
        float a = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(stateT));
        bubble.transform.position = Vector3.Lerp(flyStart, trapCentre, a);
        bubble.transform.localScale = Vector3.one * trapBubbleDiameter * Mathf.Lerp(0.3f, 1f, a);
        if (stateT >= 1f) EnterHolding();
    }

    void EnterHolding()
    {
        capHandRot = hasPointer ? pointerRot : Quaternion.identity;
        capObjRot = root.rotation;
        pivotLocal = root.InverseTransformPoint(trapCentre);   // rotate about the T's centre
        if (rootRb != null)
        {
            rbWasKinematic = rootRb.isKinematic;
            if (!rbWasKinematic)
            {
                rootRb.linearVelocity = Vector3.zero;
                rootRb.angularVelocity = Vector3.zero;
            }
            rootRb.isKinematic = true;
            rbModified = true;
        }
        bubbleCentre = trapCentre;
        smoothVel = Vector3.zero;
        stateT = 0f;
        state = State.Holding;
    }

    void LateUpdate()
    {
        if (!initialized) return;
        hasPointer = ReadPointer();   // newest controller pose, after the rig has updated
        UpdateHold(Time.deltaTime);
        UpdateRay();
    }

    void UpdateHold(float dt)
    {
        if (state != State.Holding || root == null || bubble == null || !hasPointer) return;

        stateT += dt / Mathf.Max(0.01f, attachTime);
        float a = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(stateT));
        Vector3 front = pointerPos + pointerRot * (Vector3.forward * holdDistance);
        Vector3 want = Vector3.Lerp(trapCentre, front, a);
        bubbleCentre = positionSmoothTime > 0f
            ? Vector3.SmoothDamp(bubbleCentre, want, ref smoothVel, positionSmoothTime, Mathf.Infinity, dt)
            : want;

        Quaternion handTwist = pointerRot * Quaternion.Inverse(capHandRot);
        Quaternion q = ScaleRotation(handTwist, rotationGain) * capObjRot;
        root.rotation = q;
        root.position = bubbleCentre - q * Vector3.Scale(pivotLocal, root.lossyScale);
        bubble.transform.position = bubbleCentre;
    }

    static Quaternion ScaleRotation(Quaternion q, float gain)
    {
        q.ToAngleAxis(out float angle, out Vector3 axis);
        if (float.IsNaN(axis.x) || axis.sqrMagnitude < 1e-6f) return Quaternion.identity;
        if (angle > 180f) angle -= 360f;
        return Quaternion.AngleAxis(angle * gain, axis);
    }

    /// <summary>Pops the bubble and leaves the object exactly where it is.</summary>
    void ReleaseObject(bool withPopEffect)
    {
        if (withPopEffect && bubble != null) StartPopFx();
        DestroyBubble();
        if (rbModified && rootRb != null)
        {
            rootRb.isKinematic = rbWasKinematic;
            if (!rbWasKinematic)
            {
                rootRb.linearVelocity = Vector3.zero;
                rootRb.angularVelocity = Vector3.zero;
            }
        }
        rbModified = false;
        root = null;
        rootRb = null;
        state = State.Idle;
    }

    // ------------------------------------------------------------------ ray + hover preview

    void UpdateRay()
    {
        bool show = TrialRunning && hasPointer;
        if (!show)
        {
            if (ray != null) ray.enabled = false;
            DestroyHover();
            return;
        }

        if (ray == null) CreateRay();
        ray.enabled = true;
        Vector3 dir = pointerRot * Vector3.forward;
        float len = hovering ? targetDist : rayVisualLength;
        ray.SetPosition(0, pointerPos);
        ray.SetPosition(1, pointerPos + dir * len);
        Color c = state == State.Idle ? (hovering ? rayHoverColor : rayColor) : rayHeldColor;
        ray.startColor = c;
        Color end = c; end.a *= 0.4f;
        ray.endColor = end;
        ray.startWidth = rayWidth;
        ray.endWidth = rayWidth;

        // faint preview bubble around the object that would be trapped
        if (hovering && state == State.Idle)
        {
            if (hoverBubble == null)
            {
                hoverBubble = MakeSphere("BubbleGrab_Preview", bubbleBodyColor, bubbleRimColor, hoverPreviewAlpha, out hoverMat);
                hoverBubble.transform.localScale = Vector3.one * trapBubbleDiameter;
            }
            hoverBubble.transform.position = targetCentre;
        }
        else
        {
            DestroyHover();
        }
    }

    void CreateRay()
    {
        var go = new GameObject("BubbleGrab_Ray");
        go.transform.SetParent(transform, false);
        ray = go.AddComponent<LineRenderer>();
        ray.useWorldSpace = true;
        ray.positionCount = 2;
        ray.numCapVertices = 2;
        ray.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        ray.receiveShadows = false;
        Shader sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
        rayMat = new Material(sh);
        ray.sharedMaterial = rayMat;
    }

    // ------------------------------------------------------------------ visuals

    GameObject MakeSphere(string objName, Color body, Color rim, float fade, out Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = objName;
        // Visual only: no collider, so it can never raise trigger events on the rig or the object.
        Collider c = go.GetComponent<Collider>();
        if (c != null) DestroyImmediate(c);
        mat = BubbleRide.CreateBubbleMaterial(ride != null ? ride.bubbleShader : null);
        BubbleRide.ApplyBubbleColors(mat, body, rim, fade);
        go.GetComponent<Renderer>().sharedMaterial = mat;
        return go;
    }

    void StartPopFx()
    {
        DestroyFx();
        if (bubble == null) return;
        fx = MakeSphere("BubbleGrab_Pop", bubbleBodyColor, bubbleRimColor, 1f, out fxMat);
        fx.transform.position = bubble.transform.position;
        fx.transform.localScale = bubble.transform.localScale;
        fxTimer = 0f;
    }

    void TickFx(float dt)
    {
        if (fx == null) return;
        fxTimer += dt;
        float t = Mathf.Clamp01(fxTimer / Mathf.Max(0.01f, popDuration));
        fx.transform.localScale = Vector3.one * trapBubbleDiameter * (1f + 0.3f * t);
        BubbleRide.ApplyBubbleColors(fxMat, bubbleBodyColor, bubbleRimColor, 1f - t);
        if (t >= 1f) DestroyFx();
    }

    void DestroyBubble()
    {
        if (bubble != null) Destroy(bubble);
        if (bubbleMat != null) Destroy(bubbleMat);
        bubble = null;
        bubbleMat = null;
    }

    void DestroyHover()
    {
        if (hoverBubble != null) Destroy(hoverBubble);
        if (hoverMat != null) Destroy(hoverMat);
        hoverBubble = null;
        hoverMat = null;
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
        ResetState();
    }

    void OnDestroy()
    {
        if (ray != null) Destroy(ray.gameObject);
        if (rayMat != null) Destroy(rayMat);
    }
}
