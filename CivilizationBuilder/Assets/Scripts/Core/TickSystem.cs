using UnityEngine;

// Converts real time into discrete game ticks and publishes a TickEvent each tick.
// All simulation systems should respond to TickEvent rather than Update() so game
// speed changes affect them automatically.
public class TickSystem : MonoBehaviour
{
    [SerializeField] private float secondsPerTick = 1f;

    private float _elapsed;
    private int _tickCount;
    private float _speedMultiplier = 1f;

    public void Initialize()
    {
        _elapsed = 0f;
        _tickCount = 0;
    }

    private void Update()
    {
        _elapsed += Time.deltaTime * _speedMultiplier;

        // Use while so a large delta time (e.g. after a freeze) fires multiple ticks
        // in the correct order rather than skipping them
        while (_elapsed >= secondsPerTick)
        {
            _elapsed -= secondsPerTick;
            _tickCount++;
            EventBus.Publish(new TickEvent(_tickCount));
        }
    }

    // Valid multipliers: 0 = paused, 1 = normal, 2 = fast, 5 = fastest
    public void SetSpeed(float multiplier) => _speedMultiplier = Mathf.Clamp(multiplier, 0f, 10f);
    public void Pause() => SetSpeed(0f);
    public void Resume() => SetSpeed(1f);

    public int TickCount => _tickCount;
    // How far we are through the current tick, 0 → 1. Rendering code uses this to
    // interpolate between tick states; it freezes automatically while paused.
    public float TickProgress => Mathf.Clamp01(_elapsed / secondsPerTick);
    public bool IsPaused => _speedMultiplier == 0f;
}
