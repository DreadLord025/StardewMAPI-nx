namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>
/// A lightweight success/failure result used by parsers and other fallible operations
/// so callers do not need exceptions for expected input errors.
/// </summary>
/// <typeparam name="T">The type of the value produced on success.</typeparam>
public readonly struct Result<T>
{
    private readonly T? _value;

    private Result(bool isSuccess, T? value, string? error)
    {
        IsSuccess = isSuccess;
        _value = value;
        Error = error;
    }

    /// <summary>Gets a value indicating whether the operation succeeded.</summary>
    public bool IsSuccess { get; }

    /// <summary>Gets a value indicating whether the operation failed.</summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>Gets the failure message, or <see langword="null"/> on success.</summary>
    public string? Error { get; }

    /// <summary>Gets the produced value, or throws when this result is a failure.</summary>
    /// <exception cref="InvalidOperationException">The result is a failure.</exception>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException(Error ?? "The result is a failure and has no value.");

    /// <summary>Creates a successful result.</summary>
    public static Result<T> Ok(T value) => new(true, value, null);

    /// <summary>Creates a failed result.</summary>
    public static Result<T> Fail(string error) => new(
        false,
        default,
        string.IsNullOrWhiteSpace(error) ? "Operation failed." : error);

    /// <inheritdoc />
    public override string ToString() => IsSuccess ? $"Ok({_value})" : $"Fail({Error})";
}
