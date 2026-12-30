using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace FModel.Framework;

public class ViewModel : INotifyPropertyChanged, INotifyDataErrorInfo, IDataErrorInfo
{
    private Dictionary<string, IList<string>> _validationErrors;

    public string this[string propertyName]
    {
        get
        {
            if (string.IsNullOrEmpty(propertyName))
                return Error;

            return _validationErrors != null && _validationErrors.TryGetValue(propertyName, out IList<string> validationError) ? string.Join(Environment.NewLine, validationError) : string.Empty;
        }
    }

    [JsonIgnore] public string Error => string.Join(Environment.NewLine, GetAllErrors());
    [JsonIgnore] public virtual bool HasErrors => _validationErrors is { Count: > 0 };

    public IEnumerable GetErrors(string propertyName)
    {
        if (_validationErrors == null)
            return Enumerable.Empty<object>();
        if (string.IsNullOrEmpty(propertyName))
            return _validationErrors.SelectMany(kvp => kvp.Value);

        return _validationErrors.TryGetValue(propertyName, out var errors) ? errors : Enumerable.Empty<object>();
    }

    private IEnumerable<string> GetAllErrors()
    {
        if (_validationErrors == null)
            return [];

        return _validationErrors.SelectMany(kvp => kvp.Value).Where(e => !string.IsNullOrEmpty(e));
    }

    public void AddValidationError(string propertyName, string errorMessage)
    {
        _validationErrors ??= new Dictionary<string, IList<string>>();
        if (!_validationErrors.ContainsKey(propertyName))
            _validationErrors.Add(propertyName, []);

        _validationErrors[propertyName].Add(errorMessage);
    }

    public void ClearValidationErrors(string propertyName)
    {
        _validationErrors?.Remove(propertyName);
    }

    public event PropertyChangedEventHandler PropertyChanged;
    public event EventHandler<DataErrorsChangedEventArgs> ErrorsChanged;

    protected void RaiseErrorsChanged(string propertyName)
    {
        ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
    }

    protected void RaisePropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    protected virtual bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
            return false;

        storage = value;
        RaisePropertyChanged(propertyName);
        return true;
    }
}
