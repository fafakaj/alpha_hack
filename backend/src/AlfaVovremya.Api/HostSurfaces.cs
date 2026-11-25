namespace AlfaVovremya.Api;

/// <summary>Набор HTTP-маршрутов и фоновых служб одного экземпляра.</summary>
public sealed record HostSurfaces(bool Client, bool Agent, bool Bank, bool Worker, bool Jobs)
{
    public bool Api => Client || Agent || Bank;
    public string ServiceName => (Client, Agent, Bank) switch
    {
        (true, false, false) => "api-client",
        (false, true, false) => "api-agent",
        (false, false, true) => "api-bank",
        _ when Api => "api",
        _ when Worker => "worker",
        _ => "jobs",
    };

    public static HostSurfaces From(IConfiguration config)
    {
        var value = config["Host:Surfaces"];
        if (string.IsNullOrWhiteSpace(value)) return new(true, true, true, true, true);
        var names = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0 || names.Any(n => n is not ("api" or "client" or "agent" or "bank" or "worker" or "jobs")))
            throw new InvalidOperationException($"Host:Surfaces: неизвестный набор ролей «{value}»");
        var allHttp = names.Contains("api");
        var worker = names.Contains("worker");
        return new(allHttp || names.Contains("client"), allHttp || names.Contains("agent"), allHttp || names.Contains("bank"),
            worker, names.Contains("jobs") || allHttp && worker);
    }
}
