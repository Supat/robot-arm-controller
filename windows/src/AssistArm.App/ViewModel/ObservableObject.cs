using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AssistArm.App;

/// <summary>Base for view models: raises <see cref="PropertyChanged"/> so bindings refresh.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Tell bindings that a property changed; with no argument, the calling property.</summary>
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
