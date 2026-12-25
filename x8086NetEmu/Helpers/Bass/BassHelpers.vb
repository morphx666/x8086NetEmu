Imports System.IO
Imports System.Runtime.InteropServices
Imports ManagedBass

Public Class BassHelpers
    Private Shared ReadOnly libraryPath As String = GetLibraryPath()

    ' Shared constructors run once per process, and a resolver can only be set once per assembly
    Shared Sub New()
        NativeLibrary.SetDllImportResolver(GetType(Bass).Assembly, AddressOf ResolveLibrary)
    End Sub

    ' Load BASS straight from its Bass\<platform>\<architecture> folder
    Private Shared Function ResolveLibrary(libraryName As String, assembly As Reflection.Assembly, searchPath As DllImportSearchPath?) As IntPtr
        If libraryName = "bass" AndAlso File.Exists(libraryPath) Then Return NativeLibrary.Load(libraryPath)
        Return IntPtr.Zero ' Use the default search
    End Function

    ' The library must match the architecture of the process, which can differ from the one of the OS
    Private Shared Function GetLibraryPath() As String
        Dim platform As String
        Dim architecture As String = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
        Dim fileName As String

        If OperatingSystem.IsWindows() Then
            platform = "windows"
            fileName = "bass.dll"
        ElseIf OperatingSystem.IsMacOS() Then
            platform = "macosx"
            fileName = "libbass.dylib"
        Else
            platform = "linux"
            fileName = "libbass.so"

            If RuntimeInformation.ProcessArchitecture = Runtime.InteropServices.Architecture.Arm Then
                platform = "arm"
                ' The hard-float loader only exists on hard-float systems
                architecture = If(File.Exists("/lib/ld-linux-armhf.so.3"), "hardfp", "softfp")
            End If
        End If

        ' Resolve against the executable's folder (not the process working directory, which differs
        ' between Visual Studio, dotnet run, shortcuts, etc.)
        Return IO.Path.Combine(AppContext.BaseDirectory, "Bass", platform, architecture, fileName)
    End Function

    Public Shared Function Setup() As Boolean
        Dim result As Boolean = File.Exists(libraryPath)

        If result Then
            X8086.Notify($"Bass Library: {libraryPath}", X8086.NotificationReasons.Info)
        Else
            X8086.Notify($"Sound disabled: there is no BASS library for this platform (expected at {libraryPath})", X8086.NotificationReasons.Warn)
        End If

        If result Then
            X8086.Notify("Initializing Bass", X8086.NotificationReasons.Info)

            Try
                ' BASS stays initialized for the whole process, so a rebuilt machine (hard reset) gets "already initialized"
                result = Bass.Init(-1, SpeakerAdapter.SampleRate, DeviceInitFlags.Default) OrElse Bass.LastError = Errors.Already
                If Not result Then X8086.Notify($"Sound disabled: BASS initialization failed ({Bass.LastError})", X8086.NotificationReasons.Warn)
            Catch ex As Exception When TypeOf ex Is DllNotFoundException OrElse TypeOf ex Is BadImageFormatException OrElse TypeOf ex Is EntryPointNotFoundException
                ' The library exists but can't be loaded (e.g. built for another CPU architecture)
                X8086.Notify($"Sound disabled: unable to load the BASS library ({ex.Message})", X8086.NotificationReasons.Warn)
                result = False
            End Try
        End If

        Return result
    End Function
End Class