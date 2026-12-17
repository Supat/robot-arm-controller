using System.IO;
using AssistArm.Model;

namespace AssistArm.App;

// The joint model parameters in use.
public sealed partial class AppModel
{
    // MARK: Model parameters

    /// <summary>Load param_eq.txt and param_trq.txt from the legacy parameter folder.</summary>
    public void LoadParameters(string folder)
    {
        try
        {
            string eq = Path.Combine(folder, JointEstimator.EquilibriumFileName);
            string trq = Path.Combine(folder, JointEstimator.TorqueFileName);
            _estimator = JointEstimator.FromFiles(eq, trq);
            _settings.ParamEqPath = eq;
            _settings.ParamTrqPath = trq;
            SaveSettings();
            _controller = null; // the next start uses the new model
            var s = _estimator.Summary;
            Info($"Model parameters loaded from {folder}: rest {s.AtRest:F1}°, flexor {s.PerMuscle[0]:F1}°, extensor {s.PerMuscle[1]:F1}°");
        }
        catch (Exception e) { Fail(e); }
        RaiseState();
    }

    public void UseBundledParameters()
    {
        _estimator = JointEstimator.LegacyDefault();
        _settings.ParamEqPath = _settings.ParamTrqPath = "";
        SaveSettings();
        _controller = null;
        Info("Using the built-in legacy model parameters");
        RaiseState();
    }
}
