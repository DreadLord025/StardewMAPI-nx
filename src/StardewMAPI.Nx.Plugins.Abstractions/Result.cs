namespace StardewMAPI.Nx.Plugins.Abstractions;

/// <summary>A small immutable success/failure result without exceptions for control flow.</summary>
public sealed record Result
{
    public bool IsSuccess { get; }

    public string? Error { get; }

    private Result(bool isSuccess, string? error)
    {
        IsSuccess = isSuccess;
        Error = error;
    }

    public static Result Ok() => new(true, null);

    public static Result Fail(string error) => new(false, NormalizeError(error));

    public static Result<T> Ok<T>(T value) => Result<T>.Ok(value);

    public static Result<T> Fail<T>(string error) => Result<T>.Fail(error);

    internal static string NormalizeError(string error) =>
        string.IsNullOrWhiteSpace(error) ? "Unknown error." : error;
}

/// <summary>A success value or a failure message.</summary>
public sealed record Result<T>
{
    public bool IsSuccess { get; }

    public T? Value { get; }

    public string? Error { get; }

    private Result(bool isSuccess, T? value, string? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    public static Result<T> Ok(T value) => new(true, value, null);

    public static Result<T> Fail(string error) => new(false, default, Result.NormalizeError(error));

    public TOut Match<TOut>(Func<T, TOut> onSuccess, Func<string, TOut> onFailure)
    {
        ArgumentNullException.ThrowIfNull(onSuccess);
        ArgumentNullException.ThrowIfNull(onFailure);
        return IsSuccess ? onSuccess(Value!) : onFailure(Error ?? "Unknown error.");
    }

    public T GetValueOrThrow() =>
        IsSuccess ? Value! : throw new InvalidOperationException(Error ?? "Unknown error.");
}
