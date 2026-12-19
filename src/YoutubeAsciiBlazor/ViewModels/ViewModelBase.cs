using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace YoutubeAsciiBlazor.ViewModels;

/// <summary>
/// Base class for studio view models providing <see cref="INotifyPropertyChanged"/> notifications.
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raises <see cref="PropertyChanged"/> for the specified property name.
    /// </summary>
    /// <param name="propertyName">Name of the changed property, or <see cref="string.Empty"/> / <see langword="null"/> when multiple properties changed.</param>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    /// <summary>
    /// Updates <paramref name="field"/> and raises <see cref="PropertyChanged"/> if the value changed.
    /// </summary>
    /// <typeparam name="T">Type of the property backing field.</typeparam>
    /// <param name="field">Reference to the backing field.</param>
    /// <param name="value">New value to assign.</param>
    /// <param name="propertyName">Name of the property.</param>
    /// <returns><see langword="true"/> if the field value changed; otherwise <see langword="false"/>.</returns>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
