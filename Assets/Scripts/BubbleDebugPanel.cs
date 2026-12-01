using TMPro;
using UnityEngine;

/// <summary>
/// Small world-space text panel (TextMeshPro 3D + dark background quad) that is parented to a controller anchor.
/// Used by BubbleRide to show tuning values on the left hand in the headset. No colliders, so it never triggers anything.
/// Size: world em height of the text = fontSize * 0.1 * scale (TextMeshPro 3D uses a 0.1 factor), e.g. 16 * 0.1 * 0.01 = 1.6 cm.
/// </summary>
public class BubbleDebugPanel
{
    GameObject root;
    TextMeshPro text;
    GameObject background;
    Material backgroundMaterial;
    string lastText;

    public bool Visible
    {
        get => root != null && root.activeSelf;
        set { if (root != null) root.SetActive(value); }
    }

    public static BubbleDebugPanel Create(Transform parent, Vector3 localPosition, float tiltDegrees,
                                          float fontSize, float scale, Vector2 sizeMeters)
    {
        var panel = new BubbleDebugPanel();

        panel.root = new GameObject("BubbleRide_DebugPanel");
        panel.root.transform.SetParent(parent, false);
        panel.root.transform.localPosition = localPosition;
        // Looking along the panel's +z you read the text. Tilt it up toward the user's eyes.
        panel.root.transform.localRotation = Quaternion.Euler(tiltDegrees, 0f, 0f);

        // dark background (a quad, collider removed immediately), slightly behind the text
        panel.background = GameObject.CreatePrimitive(PrimitiveType.Quad);
        panel.background.name = "Background";
        Collider c = panel.background.GetComponent<Collider>();
        if (c != null) Object.DestroyImmediate(c);
        panel.background.transform.SetParent(panel.root.transform, false);
        panel.background.transform.localPosition = new Vector3(0f, 0f, 0.002f);
        panel.background.transform.localScale = new Vector3(sizeMeters.x, sizeMeters.y, 1f);
        Shader sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        panel.backgroundMaterial = new Material(sh) { color = new Color(0f, 0f, 0f, 0.7f) };
        panel.background.GetComponent<Renderer>().sharedMaterial = panel.backgroundMaterial;

        // text
        var textObject = new GameObject("Text");
        textObject.transform.SetParent(panel.root.transform, false);
        textObject.transform.localScale = Vector3.one * scale;
        panel.text = textObject.AddComponent<TextMeshPro>();
        panel.text.fontSize = fontSize;
        panel.text.color = Color.white;
        panel.text.alignment = TextAlignmentOptions.TopLeft;
        panel.text.textWrappingMode = TextWrappingModes.NoWrap;
        panel.text.overflowMode = TextOverflowModes.Overflow;
        panel.text.rectTransform.sizeDelta = new Vector2(sizeMeters.x / scale, sizeMeters.y / scale);
        panel.text.rectTransform.localPosition = Vector3.zero;
        return panel;
    }

    public void SetText(string value)
    {
        if (text == null || value == lastText) return;
        lastText = value;
        text.text = value;
    }

    public void Destroy()
    {
        if (root != null) Object.Destroy(root);
        if (backgroundMaterial != null) Object.Destroy(backgroundMaterial);
        root = null;
        text = null;
        background = null;
        backgroundMaterial = null;
    }
}
