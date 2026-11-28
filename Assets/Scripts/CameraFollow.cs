using UnityEngine;

[DefaultExecutionOrder(100)]
[RequireComponent(typeof(Camera))]
public class CameraFollow : MonoBehaviour
{
    public Transform target;
    public float smoothSpeed = 10f;
    public Vector3 offset = new Vector3(0f, 0f, -10f);
    // 初始视野覆盖更大的战斗区域，参考割草游戏的宽阔战场。
    public float orthographicSize = 7.2f;
    public float levelViewStep = 0.2f;
    public float maxOrthographicSize = 9.5f;
    public float zoomSmoothTime = 0.18f;
    public float lookAheadDistance = 1.4f;
    public float lookAheadSmoothTime = 0.22f;
    public float teleportDistance = 15f;
    public Camera viewCamera;
    public PlayerController playerController;
    public Vector3 followVelocity;
    public Vector3 lookAheadVelocity;
    public Vector3 currentLookAhead;
    public Vector3 previousTargetPosition;
    public Transform trackedTarget;
    public PlayerStats playerStats;
    public float targetOrthographicSize;
    public float zoomVelocity;
    public int trackedLevel = 1;
    public bool levelSubscribed;
    public bool initialized;
    // 受击镜头震动：以叠加偏移实现，不污染跟随的 SmoothDamp 基准位置。
    Vector3 appliedShake;
    float appliedRoll;
    float shakeMagnitude;
    float shakeTimer;
    float shakeDuration;
    public float shakeRollFactor = 7f;

    void Awake() { viewCamera = GetComponent<Camera>(); }
    void OnEnable() { initialized = false; }
    void Start()
    {
        orthographicSize = GameBalance.Get("camera.ortho_base", orthographicSize);
        levelViewStep = GameBalance.Get("camera.ortho_per_level", levelViewStep);
        maxOrthographicSize = GameBalance.Get("camera.ortho_max", maxOrthographicSize);
        lookAheadDistance = GameBalance.Get("camera.look_ahead", lookAheadDistance);
        shakeRollFactor = GameBalance.Get("player.hit_shake_roll", shakeRollFactor);
        playerStats = FindAnyObjectByType<PlayerStats>();
        if (playerStats != null)
        {
            playerStats.OnLevelUp += HandleLevelUp;
            levelSubscribed = true;
            trackedLevel = Mathf.Max(1, playerStats.level);
        }
        ApplyLevelView(trackedLevel, true);
        SnapToTarget();
    }

    void LateUpdate()
    {
        transform.position -= appliedShake;
        TickFollow(Time.deltaTime);
        TickZoom(Time.deltaTime);
        TickShake(Time.deltaTime);
        transform.position += appliedShake;
        // 无条件写回：timeScale=0 时 TickFollow 提前 return 不再复位旋转，若只在 roll≠0 时写，
        // 受击瞬间暂停会把画面永久冻歪。
        transform.rotation = Quaternion.Euler(0f, 0f, appliedRoll);
    }

    public void Shake(float magnitude, float duration)
    {
        if (magnitude <= 0f || duration <= 0f) return;
        shakeMagnitude = magnitude;
        shakeDuration = duration;
        shakeTimer = duration;
    }

    // 暂停/选卡时收手：下一帧 LateUpdate 的“先减后加”会把残余偏移归零，roll 同步复位。
    public void StopShake()
    {
        shakeTimer = 0f;
        shakeMagnitude = 0f;
        shakeDuration = 0f;
    }

    void TickShake(float deltaTime)
    {
        if (shakeTimer <= 0f) { appliedShake = Vector3.zero; appliedRoll = 0f; return; }
        shakeTimer -= deltaTime;
        float t = Mathf.Clamp01(shakeTimer / Mathf.Max(0.0001f, shakeDuration));
        // 平方衰减：前段猛烈、尾段迅速收回，读起来更"脆"而不是均匀摇晃。
        float mag = shakeMagnitude * t * t;
        appliedShake = new Vector3(Random.Range(-mag, mag), Random.Range(-mag, mag), 0f);
        appliedRoll = Random.Range(-mag, mag) * shakeRollFactor;
        if (shakeTimer <= 0f) { appliedShake = Vector3.zero; appliedRoll = 0f; shakeMagnitude = 0f; shakeDuration = 0f; }
    }

    public void SnapToTarget()
    {
        if (target == null) return;
        if (viewCamera == null) viewCamera = GetComponent<Camera>();
        playerController = target.GetComponent<PlayerController>();
        trackedTarget = target;
        currentLookAhead = DesiredLookAhead();
        followVelocity = Vector3.zero;
        lookAheadVelocity = Vector3.zero;
        previousTargetPosition = target.position;
        transform.SetPositionAndRotation(target.position + offset + currentLookAhead, Quaternion.identity);
        viewCamera.orthographic = true;
        if (targetOrthographicSize <= 0f) ApplyLevelView(trackedLevel, true);
        viewCamera.orthographicSize = Mathf.Max(1f, targetOrthographicSize);
        initialized = true;
    }

    public void HandleLevelUp(int newLevel)
    {
        ApplyLevelView(newLevel, false);
    }

    public float GetViewSizeForLevel(int level)
    {
        return Mathf.Clamp(orthographicSize + Mathf.Max(0, level - 1) * levelViewStep,
            1f, Mathf.Max(orthographicSize, maxOrthographicSize));
    }

    public void ApplyLevelView(int level, bool instant)
    {
        trackedLevel = Mathf.Max(1, level);
        targetOrthographicSize = GetViewSizeForLevel(trackedLevel);
        if (instant || viewCamera == null || !initialized)
        {
            zoomVelocity = 0f;
            if (viewCamera != null) viewCamera.orthographicSize = targetOrthographicSize;
        }
    }

    public void TickZoom(float deltaTime)
    {
        if (viewCamera == null || deltaTime <= 0f || targetOrthographicSize <= 0f) return;
        viewCamera.orthographicSize = Mathf.SmoothDamp(viewCamera.orthographicSize,
            targetOrthographicSize, ref zoomVelocity, Mathf.Max(0.01f, zoomSmoothTime),
            Mathf.Infinity, deltaTime);
    }

    public Vector3 DesiredLookAhead()
    {
        if (target == null || playerController == null || !playerController.autoMove) return Vector3.zero;
        // Use the same interpolated pose as the visible player and arrow.
        return target.up * Mathf.Max(0f, lookAheadDistance);
    }

    public void TickFollow(float deltaTime)
    {
        if (target == null) { initialized = false; return; }
        if (!initialized || trackedTarget != target ||
            Vector3.Distance(previousTargetPosition, target.position) > teleportDistance)
        {
            SnapToTarget();
            return;
        }
        if (deltaTime <= 0f) return; // Freeze framing during upgrades and game over.
        previousTargetPosition = target.position;
        currentLookAhead = Vector3.SmoothDamp(currentLookAhead, DesiredLookAhead(),
            ref lookAheadVelocity, Mathf.Max(0.01f, lookAheadSmoothTime), Mathf.Infinity, deltaTime);
        Vector3 desired = target.position + offset + currentLookAhead;
        transform.position = Vector3.SmoothDamp(transform.position, desired,
            ref followVelocity, 1f / Mathf.Max(0.1f, smoothSpeed), Mathf.Infinity, deltaTime);
        transform.rotation = Quaternion.identity;
    }

    void OnDestroy()
    {
        if (levelSubscribed && playerStats != null)
            playerStats.OnLevelUp -= HandleLevelUp;
    }
}
