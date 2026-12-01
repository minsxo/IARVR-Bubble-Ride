using UnityEngine;

/// <summary>
/// The only turning in the course: a snap turn on the RIGHT thumbstick with a short vignette. Meta's own turners are
/// switched off by BubbleMetaLocomotionLock, so this is the single source of rotation.
///
/// - Flick the right stick left/right: the view darkens (vignette), the rig turns by snapTurnDegrees around the head at the
///   darkest moment, then the vignette fades out.
/// - Pulling the stick back or pushing it forward does nothing; a flick only counts when it is mostly sideways
///   (|y| &lt; maxVerticalRatio * |x|). The stick has to return near the centre before the next turn (re-arm).
///
/// Created and driven by BubbleRide (Initialize / Tick). The vignette is a procedurally textured quad parented to the head
/// (no collider, no asset files).
/// </summary>
[DisallowMultipleComponent]
public class BubbleTurnComfort : MonoBehaviour
{
    [Header("Snap turn (right thumbstick)")]
    public bool turnEnabled = true;
    [Range(5f, 90f)] public float snapTurnDegrees = 20f;
    [Tooltip("The stick's sideways value must reach this to start a turn.")]
    [Range(0.3f, 1f)] public float stickThreshold = 0.75f;
    [Tooltip("A flick only counts when |vertical| is below this fraction of |horizontal|, so pulling back / pushing forward never turns.")]
    [Range(0.1f, 1f)] public float maxVerticalRatio = 0.7f;
    [Tooltip("The stick must come back within this distance of the centre before the next turn.")]
    [Range(0.05f, 0.6f)] public float rearmThreshold = 0.3f;

    [Header("Vignette during the turn")]
    public bool fadeEnabled = true;
    [Tooltip("Peak darkness at the edges of the view when the turn happens (0 = off, 1 = black).")]
    [Range(0f, 1f)] public float fadeStrength = 0.8f;
    [Tooltip("Seconds the vignette takes to build up before the rig turns.")]
    public float fadeInSeconds = 0.06f;
    [Tooltip("Seconds the vignette takes to fade out after the turn.")]
    public float fadeSeconds = 0.2f;
    [Tooltip("Radius (0..1 of the view) that stays clear; larger = smaller dark ring.")]
    [Range(0.05f, 0.9f)] public float vignetteInnerRadius = 0.3f;
    [Tooltip("Distance of the overlay quad in front of the eyes (m) and its size (m).")]
    public float overlayDistance = 0.25f;
    public float overlaySize = 1.6f;

    [Header("Debug (read only)")]
    [SerializeField] float fadeAlpha;
    [SerializeField] string phaseName = "Idle";

    enum Phase { Idle, FadingIn, FadingOut }

    Transform head;
    IBubbleInput input;
    Phase phase = Phase.Idle;
    float phaseT;
    float pendingSign;
    bool armed = true;

    GameObject overlay;
    Material overlayMaterial;
    Texture2D overlayTexture;
    float builtInner = -1f;

    public void Initialize(Transform headTransform, IBubbleInput inputRef)
    {
        head = headTransform;
        input = inputRef;
        armed = true;
        phase = Phase.Idle;
    }

    /// <summary>Called every frame from BubbleRide.Tick.</summary>
    public void Tick(float dt)
    {
        if (input == null || head == null) return;

        Vector2 s = input.SnapTurnAxis;
        float ax = Mathf.Abs(s.x);
        float ay = Mathf.Abs(s.y);

        if (turnEnabled && armed && phase == Phase.Idle && ax >= stickThreshold && ay <= ax * maxVerticalRatio)
        {
            armed = false;
            pendingSign = Mathf.Sign(s.x);
            BeginTurn();
        }
        if (ax < rearmThreshold && ay < rearmThreshold + 0.2f) armed = true;

        TickPhase(dt);
    }

    void BeginTurn()
    {
        if (fadeEnabled && fadeStrength > 0.001f)
        {
            phase = Phase.FadingIn;
            phaseT = 0f;
        }
        else
        {
            DoTurn();
        }
    }

    void TickPhase(float dt)
    {
        switch (phase)
        {
            case Phase.FadingIn:
                phaseT += dt / Mathf.Max(0.01f, fadeInSeconds);
                fadeAlpha = fadeStrength * Mathf.Clamp01(phaseT);
                if (phaseT >= 1f)
                {
                    DoTurn();                      // darkest moment: turn now
                    phase = Phase.FadingOut;
                    phaseT = 0f;
                }
                break;
            case Phase.FadingOut:
                phaseT += dt / Mathf.Max(0.02f, fadeSeconds);
                float k = 1f - Mathf.Clamp01(phaseT);
                fadeAlpha = fadeStrength * k * k;
                if (phaseT >= 1f) { phase = Phase.Idle; fadeAlpha = 0f; }
                break;
            default:
                fadeAlpha = 0f;
                break;
        }
        phaseName = phase.ToString();
    }

    void DoTurn()
    {
        float angle = pendingSign * snapTurnDegrees;
        // Rotate the whole rig around the player's head (vertical axis), so the player turns on the spot.
        transform.RotateAround(head.position, Vector3.up, angle);
        Debug.Log($"[BubbleTurnComfort] snap turn {angle:+0;-0} deg");
    }

    /// <summary>Right-click the component in Play mode to preview a right snap turn with the vignette.</summary>
    [ContextMenu("Test Snap Turn Right")]
    void TestSnapTurnRight()
    {
        if (phase != Phase.Idle) return;
        pendingSign = 1f;
        BeginTurn();
    }

    // ------------------------------------------------------------------ vignette overlay

    void LateUpdate()
    {
        if (fadeAlpha < 0.005f)
        {
            if (overlay != null && overlay.activeSelf) overlay.SetActive(false);
            return;
        }
        if (head == null) return;

        EnsureOverlay();
        if (!overlay.activeSelf) overlay.SetActive(true);
        overlay.transform.localPosition = new Vector3(0f, 0f, overlayDistance);
        overlay.transform.localScale = new Vector3(overlaySize, overlaySize, 1f);
        overlayMaterial.color = new Color(0f, 0f, 0f, fadeAlpha);
    }

    void EnsureOverlay()
    {
        if (overlay == null)
        {
            overlay = GameObject.CreatePrimitive(PrimitiveType.Quad);
            overlay.name = "BubbleTurnComfort_Vignette";
            Collider c = overlay.GetComponent<Collider>();
            if (c != null) DestroyImmediate(c);
            overlay.transform.SetParent(head, false);
            overlay.transform.localRotation = Quaternion.identity;

            Shader sh = Shader.Find("Sprites/Default");
            if (sh == null) sh = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
            overlayMaterial = new Material(sh);
            overlayMaterial.renderQueue = 4000;   // after everything else
            var r = overlay.GetComponent<Renderer>();
            r.sharedMaterial = overlayMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }
        if (overlayTexture == null || !Mathf.Approximately(builtInner, vignetteInnerRadius)) BuildTexture();
    }

    // Radial alpha: clear inside vignetteInnerRadius, opaque at the edge. RGB stays black.
    void BuildTexture()
    {
        const int size = 128;
        if (overlayTexture == null)
            overlayTexture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };

        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) / size * 2f - 1f;
                float dy = (y + 0.5f) / size * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);              // 0 centre .. 1 edge middle .. 1.41 corner
                float a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(vignetteInnerRadius, 1f, r));
                pixels[y * size + x] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt(a * 255f));
            }
        }
        overlayTexture.SetPixels32(pixels);
        overlayTexture.Apply(false);
        overlayMaterial.mainTexture = overlayTexture;
        builtInner = vignetteInnerRadius;
    }

    void OnDisable()
    {
        if (overlay != null) overlay.SetActive(false);
        phase = Phase.Idle;
        fadeAlpha = 0f;
    }

    void OnDestroy()
    {
        if (overlay != null) Destroy(overlay);
        if (overlayMaterial != null) Destroy(overlayMaterial);
        if (overlayTexture != null) Destroy(overlayTexture);
    }
}
