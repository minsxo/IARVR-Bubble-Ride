using System.Collections.Generic;
using System.Text;
using Oculus.Interaction;
using Oculus.Interaction.Locomotion;
using UnityEngine;

/// <summary>
/// Bubble Ride must be the only locomotion technique. The player rig (OVRCameraRigInteraction) contains Meta's Interaction SDK
/// locomotion: teleport, slide (left stick), step (D-pad flicks, including pulling the stick back), turners, and the
/// PlayerLocomotor that applies their events. This component switches all of it off at runtime by setting
/// Behaviour.enabled = false on the instances in the scene. No package file or prefab is edited, and the hand/controller
/// interactors for grabbing, ray and poke are left alone.
///
/// It runs before other scripts every frame and re-applies the lock, so components that get created or re-enabled later are
/// caught too. Turning is provided by BubbleTurnComfort (own snap turn on the right stick, with vignette).
/// To remove the lock: delete this file and the lines that mention BubbleMetaLocomotionLock in BubbleRide.cs.
/// </summary>
[DefaultExecutionOrder(-1000)]
[DisallowMultipleComponent]
public class BubbleMetaLocomotionLock : MonoBehaviour
{
    [Tooltip("Disable Meta's built-in locomotion (teleport, slide, step, turners, PlayerLocomotor) at runtime.")]
    public bool lockMetaLocomotion = true;
    [Tooltip("Seconds between full scene scans for Meta locomotion components (they may be created later).")]
    public float rescanSeconds = 3f;

    [Header("Debug (read only)")]
    [SerializeField] int lockedComponents;
    [SerializeField] string lockedSummary = "";

    readonly List<Behaviour> targets = new List<Behaviour>();
    float scanTimer;
    string lastLoggedSummary;

    void Awake()
    {
        Rescan();
        ApplyLock();
    }

    void Update()
    {
        if (!lockMetaLocomotion) return;
        scanTimer -= Time.unscaledDeltaTime;
        if (scanTimer <= 0f) Rescan();
        ApplyLock();
    }

    void ApplyLock()
    {
        for (int i = 0; i < targets.Count; i++)
        {
            Behaviour b = targets[i];
            if (b != null && b.enabled) b.enabled = false;
        }
    }

    void Rescan()
    {
        scanTimer = Mathf.Max(0.5f, rescanSeconds);
        if (!lockMetaLocomotion) return;
        targets.Clear();

        // Everything that produces or consumes locomotion events (teleport, slide, step, turners, PlayerLocomotor ...).
        foreach (MonoBehaviour mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (mb == null || mb is BubbleMetaLocomotionLock) continue;
            if (mb is ILocomotionEventBroadcaster || mb is ILocomotionEventHandler ||
                mb is LocomotionEventsConnection ||
                mb is LocomotionAxisTurnerInteractor || mb is LocomotionTurnerInteractor)
            {
                targets.Add(mb);
            }
        }

        // The D-pad wrapper that triggers StepLeft/StepRight/StepBackward lives next to the step broadcaster.
        foreach (DPadUnityEventWrapper dpad in FindObjectsByType<DPadUnityEventWrapper>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (dpad.GetComponentInParent<StepLocomotionBroadcaster>(true) != null ||
                dpad.GetComponentInChildren<StepLocomotionBroadcaster>(true) != null)
                targets.Add(dpad);
        }

        // summary
        var counts = new SortedDictionary<string, int>();
        foreach (Behaviour b in targets)
        {
            string n = b.GetType().Name;
            counts[n] = counts.TryGetValue(n, out int c) ? c + 1 : 1;
        }
        var sb = new StringBuilder();
        foreach (KeyValuePair<string, int> kv in counts) sb.Append(sb.Length > 0 ? ", " : "").Append(kv.Key).Append(" x").Append(kv.Value);
        lockedComponents = targets.Count;
        lockedSummary = sb.ToString();
        if (lockedSummary != lastLoggedSummary)
        {
            lastLoggedSummary = lockedSummary;
            Debug.Log($"[BubbleMetaLocomotionLock] Disabled {targets.Count} Meta locomotion component(s): {(lockedSummary.Length > 0 ? lockedSummary : "(none found)")}");
        }
    }
}
