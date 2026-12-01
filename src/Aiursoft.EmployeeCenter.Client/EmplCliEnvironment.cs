using System.Text;

namespace Aiursoft.EmployeeCenter.Client;

public sealed record EmplCliEnvironment(
    string CredentialsFilePath,
    Func<string, string?> GetEnvironmentVariable,
    Func<string?> ReadLine,
    Func<string> ReadSecretLine)
{
    public static EmplCliEnvironment Default { get; } = new(
        EmplCredentials.DefaultFilePath,
        Environment.GetEnvironmentVariable,
        Console.ReadLine,
        ReadSecretFromConsole);

    private static string ReadSecretFromConsole()
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine()?.Trim() ?? string.Empty;
        }

        var value = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                return value.ToString().Trim();
            }

            if (key.Key == ConsoleKey.Escape)
            {
                return string.Empty;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (value.Length > 0)
                {
                    value.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                value.Append(key.KeyChar);
            }
        }
    }
}
