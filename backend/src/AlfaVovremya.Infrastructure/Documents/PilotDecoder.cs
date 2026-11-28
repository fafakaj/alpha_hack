using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AlfaVovremya.Infrastructure.Documents;

internal sealed class PilotReadException(string issue) : Exception(issue);

internal static class PilotDecoder
{
    // Выполняются только фиксированные программы. prlimit ограничивает и чтение метаданных.
    public static async Task<string> RunAsync(string directory, string program, string[] arguments,
        int maxOutputBytes, CancellationToken ct)
    {
        var start = new ProcessStartInfo("prlimit")
        {
            UseShellExecute = false, WorkingDirectory = directory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true
        };
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.Environment["LC_ALL"] = "C";
        start.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (var arg in new[] { "--as=536870912", "--fsize=50331648", "--core=0", "--cpu=30", "--", "/usr/bin/python3", "-I",
                         Path.Combine(AppContext.BaseDirectory, "decoder_sandbox.py"), program }
                     .Concat(arguments))
            start.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception) { throw new PilotReadException("decoder_unavailable"); }
        process.StandardInput.Close();
        var drainErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer, ct)) != 0)
            {
                if (output.Length + count > maxOutputBytes)
                    throw new PilotReadException("output_limit");
                output.Write(buffer, 0, count);
            }
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new PilotReadException("decoder_failed");
            return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            await drainErrors;
        }
    }
}
