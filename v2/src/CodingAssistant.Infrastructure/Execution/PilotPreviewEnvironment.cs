using CodingAssistant.Domain;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Explicit child environment; never changes the owner's process environment or passes arbitrary secrets.</summary>
internal static class PilotPreviewEnvironment
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "SystemRoot", "SystemDrive", "WINDIR", "PATH", "PATHEXT", "TEMP", "TMP", "USERPROFILE",
        "HOMEDRIVE", "HOMEPATH", "LOCALAPPDATA", "APPDATA", "PROGRAMDATA", "ProgramFiles",
        "ProgramFiles(x86)", "ProgramW6432", "COMPUTERNAME", "USERNAME", "USERDOMAIN",
    };

    internal static string Build(IEnumerable<KeyValuePair<string, string?>> inherited, string nodeHash,
        string dockerPath, string dockerHash)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in inherited)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (key.StartsWith("NODE_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("OPENSSL_CONF", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("OPENSSL_MODULES", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
            }

            if (Allowed.Contains(key))
            {
                if (value.Contains('\0') || !values.TryAdd(key, value))
                {
                    throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
                }
            }
        }

        values["CA_PILOT_NODE_SHA256"] = nodeHash;
        values["CA_EVALUATION_DOCKER_EXE"] = dockerPath;
        values["CA_EVALUATION_DOCKER_SHA256"] = dockerHash;
        if (values.Values.Any(value => value.Contains('\0')))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        var block = string.Join("\0", values.Select(pair => pair.Key + "=" + pair.Value)) + "\0\0";
        if (block.Length > 32767)
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        return block;
    }
}
