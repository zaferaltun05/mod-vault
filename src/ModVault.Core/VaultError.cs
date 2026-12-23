namespace ModVault.Core;

/// <summary>Attaches a stable code and its details to an exception, so the page can show it in the user's language.</summary>
public static class VaultError
{
    public static T With<T>(T error, string code, string detail = "") where T : Exception
    {
        error.Data["code"] = code;
        error.Data["detail"] = detail;
        return error;
    }

    public static InvalidDataException Data(string code, string message, string detail = "") =>
        With(new InvalidDataException(message), code, detail);

    public static ArgumentException Argument(string code, string message, string detail = "") =>
        With(new ArgumentException(message), code, detail);

    public static KeyNotFoundException GameMissing(string gameId) =>
        With(new KeyNotFoundException($"Game '{gameId}' not found."), "gameMissing", gameId);

    public static KeyNotFoundException ModMissing(string modId) =>
        With(new KeyNotFoundException($"Mod '{modId}' not found."), "modMissing", modId);
}
