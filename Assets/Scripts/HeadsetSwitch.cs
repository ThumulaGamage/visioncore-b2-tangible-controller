// The XR Device Simulator in the scene is for working without a headset. While it is active it removes the
// real headset from the input devices, so the view would not follow the head and the real controllers would
// compete with simulated ones. This turns it off when a real headset has started, and keeps it otherwise.
// Nothing to set up: it runs by itself when Play starts.

using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;
using UnityEngine.XR.Management;

public static class HeadsetSwitch
{
    // Before the scene starts: once the simulator has been enabled, the headset is already removed.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void UseRealHeadset()
    {
        XRGeneralSettings settings = XRGeneralSettings.Instance;
        bool headset = settings != null && settings.Manager != null && settings.Manager.activeLoader != null;
        var simulators = Object.FindObjectsByType<SimulatedDeviceLifecycleManager>(FindObjectsInactive.Include);
        if (headset)
            foreach (var simulator in simulators) simulator.gameObject.SetActive(false);
        Debug.Log(headset ? "Headset found: the view follows it (" + simulators.Length + " XR simulator turned off)."
                          : "No headset: using the XR simulator, if the scene has one.");
    }
}
