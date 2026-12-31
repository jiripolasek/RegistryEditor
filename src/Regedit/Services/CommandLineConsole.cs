// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Console;

namespace JPSoftworks.Regedit.Services;

internal enum CommandLineExitCode
{
    Success = 0,
    Failure = 1,
    InvalidArguments = 2,
    Incomplete = 3,
    Canceled = 130
}

internal sealed class CommandLineConsole : IDisposable
{
    private readonly bool _attached;

    internal TextWriter Output { get; }

    internal TextWriter Error { get; }

    internal CommandLineConsole()
    {
        // Attaching the GUI process can replace inherited file or pipe handles. Capture each one first.
        var output = Console.IsOutputRedirected ? Console.OpenStandardOutput() : Stream.Null;
        var error = Console.IsErrorRedirected ? Console.OpenStandardError() : Stream.Null;
        this._attached = PInvoke.AttachConsole(PInvoke.ATTACH_PARENT_PROCESS);
        this.Output = CreateWriter(output, STD_HANDLE.STD_OUTPUT_HANDLE);
        this.Error = CreateWriter(error, STD_HANDLE.STD_ERROR_HANDLE);
    }

    private static unsafe TextWriter CreateWriter(Stream stream, STD_HANDLE id)
    {
        if (stream != Stream.Null)
        {
            return new StreamWriter(stream, new UTF8Encoding(false));
        }

        var handle = PInvoke.GetStdHandle(id);
        CONSOLE_MODE mode;
        return PInvoke.GetConsoleMode(handle, &mode) ? new ConsoleWriter(handle) : TextWriter.Null;
    }

    internal async Task<CommandLineExitCode> RunAsync(Func<CancellationToken, Task<CommandLineExitCode>> command)
    {
        if (this.Output == TextWriter.Null)
        {
            this.Error.WriteLine(AppStrings.CommandLine_Find);
            return CommandLineExitCode.Failure;
        }

        using var cancellation = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs args)
        {
            args.Cancel = true;
            cancellation.Cancel();
        }

        Console.CancelKeyPress += Cancel;
        try
        {
            return await command(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            this.Error.WriteLine(AppStrings.Operation_Canceled);
            return CommandLineExitCode.Canceled;
        }
        catch (Exception ex)
        {
            this.Error.WriteLine(ex.Message);
            return CommandLineExitCode.Failure;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }
    }

    public void Dispose()
    {
        try
        {
            this.Error.Dispose();
            this.Output.Dispose();
        }
        finally
        {
            if (this._attached)
            {
                PInvoke.FreeConsole();
            }
        }
    }

    // Write Unicode directly without changing the caller's console code page.
    private sealed class ConsoleWriter(HANDLE handle) : TextWriter
    {
        public override Encoding Encoding => Encoding.Unicode;

        public override void Write(char value) => this.Write(value.ToString());

        public override unsafe void Write(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            fixed (char* buffer = value)
            {
                var offset = 0;
                while (offset < value.Length)
                {
                    uint written;
                    if (!PInvoke.WriteConsole(handle, buffer + offset, (uint)(value.Length - offset), &written, null) || written == 0)
                    {
                        throw new IOException(Marshal.GetLastPInvokeErrorMessage());
                    }

                    offset += (int)written;
                }
            }
        }
    }
}
