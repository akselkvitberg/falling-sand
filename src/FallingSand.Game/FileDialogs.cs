using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FallingSand.Core;

namespace FallingSand.Game;

/// <summary>The file dialogs of the system: those of Windows, or zenity or kdialog on Linux.</summary>
public static class FileDialogs
{
    private const int OverwritePrompt = 0x2, HideReadOnly = 0x4, NoChangeDirectory = 0x8, PathMustExist = 0x800, FileMustExist = 0x1000;
    private const int MaxPath = 4096;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int Size;
        public nint Owner, Instance;
        public string Filter;
        public nint CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public nint File;
        public int MaxFile;
        public nint FileTitle;
        public int MaxFileTitle;
        public string? InitialDirectory, Title;
        public int Flags;
        public short FileOffset, FileExtension;
        public string DefaultExtension;
        public nint CustomData, Hook, TemplateName, Reserved1;
        public int Reserved2, FlagsEx;
    }

    [DllImport("comdlg32", CharSet = CharSet.Unicode)]
    private static extern bool GetSaveFileNameW(ref OpenFileName settings);

    [DllImport("comdlg32", CharSet = CharSet.Unicode)]
    private static extern bool GetOpenFileNameW(ref OpenFileName settings);

    /// <summary>
    /// Asks for a file on a thread of its own, so that the window behind keeps running. The result is null if the user cancels.
    /// </summary>
    public static Task<string?> Ask(bool save, nint owner, string suggestion)
    {
        var result = new TaskCompletionSource<string?>();
        var thread = new Thread(() =>
        {
            try { result.SetResult(OperatingSystem.IsWindows() ? Show(save, owner, suggestion) : ShowOnLinux(save, suggestion)); }
            catch (Exception e) { result.SetException(e); }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA); // The dialog loads shell extensions, which require it.
        thread.Start();
        return result.Task;
    }

    [SupportedOSPlatform("windows")]
    private static string? Show(bool save, nint owner, string suggestion)
    {
        nint path = Marshal.AllocHGlobal(MaxPath * sizeof(char));
        try
        {
            char[] initial = (suggestion + "\0").ToCharArray();
            Marshal.Copy(initial, 0, path, initial.Length);
            var settings = new OpenFileName
            {
                Size = Marshal.SizeOf<OpenFileName>(),
                Owner = owner,
                Filter = $"Falling sand worlds (*.{WorldFile.Extension})\0*.{WorldFile.Extension}\0All files\0*.*\0",
                FilterIndex = 1,
                File = path,
                MaxFile = MaxPath,
                DefaultExtension = WorldFile.Extension,
                Flags = NoChangeDirectory | HideReadOnly | PathMustExist | (save ? OverwritePrompt : FileMustExist),
            };
            return (save ? GetSaveFileNameW(ref settings) : GetOpenFileNameW(ref settings)) ? Marshal.PtrToStringUni(path) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(path);
        }
    }

    private static string? ShowOnLinux(bool save, string suggestion)
    {
        string pattern = $"*.{WorldFile.Extension}";
        string start = Path.GetFullPath(suggestion == "" ? "." : suggestion);
        string[] zenity = ["--file-selection", $"--file-filter=Falling sand worlds | {pattern}", "--file-filter=All files | *"];
        if (save) zenity = [.. zenity, "--save", "--confirm-overwrite", $"--filename={start}"];
        string[] kdialog = [save ? "--getsavefilename" : "--getopenfilename", start, $"{pattern}|Falling sand worlds"];

        string? path;
        try { path = Run("zenity", zenity); }
        catch (Win32Exception) // Not installed.
        {
            try { path = Run("kdialog", kdialog); }
            catch (Win32Exception) { throw new PlatformNotSupportedException("File dialogs need zenity or kdialog. Please install one of them."); }
        }
        // The dialog has only asked about overwriting the name without the extension.
        if (path is null || !save || Path.HasExtension(path)) return path;
        string full = $"{path}.{WorldFile.Extension}";
        return File.Exists(full) ? throw new IOException($"{Path.GetFileName(full)} already exists.") : full;
    }

    /// <summary>Returns what the program prints, or null if the user cancels.</summary>
    private static string? Run(string program, string[] arguments)
    {
        using Process process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })!;
        string output = process.StandardOutput.ReadToEnd().TrimEnd('\n');
        process.WaitForExit();
        return process.ExitCode == 0 && output != "" ? output : null;
    }
}
