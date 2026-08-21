Option Strict On
Option Explicit On

Imports System
Imports System.Runtime.InteropServices

''' <summary>
''' Minimal winmm.dll (Windows multimedia) interop for WaveIn capture and
''' WaveOut playback. No external dependencies, works on any Windows.
''' </summary>
Namespace Looper

    Friend Module Winmm

        ' ---- flags / constants -------------------------------------------------
        Public Const CALLBACK_FUNCTION As Integer = &H30000
        Public Const WAVE_FORMAT_PCM As Short = 1
        Public Const WAVE_MAPPER As Integer = -1
        Public Const MMSYSERR_NOERROR As Integer = 0

        Public Const WOM_OPEN As Integer = &H3BB
        Public Const WOM_CLOSE As Integer = &H3BC
        Public Const WOM_DONE As Integer = &H3BD
        Public Const WIM_OPEN As Integer = &H3BE
        Public Const WIM_CLOSE As Integer = &H3BF
        Public Const WIM_DATA As Integer = &H3C0

        ' ---- native structures --------------------------------------------------
        <StructLayout(LayoutKind.Sequential, Pack:=1)>
        Public Structure WAVEFORMATEX
            Public wFormatTag As Short      ' WAVE_FORMAT_PCM
            Public nChannels As Short
            Public nSamplesPerSec As Integer
            Public nAvgBytesPerSec As Integer
            Public nBlockAlign As Short
            Public wBitsPerSample As Short
            Public cbSize As Short
        End Structure

        <StructLayout(LayoutKind.Sequential)>
        Public Structure WAVEHDR
            Public lpData As IntPtr
            Public dwBufferLength As Integer
            Public dwBytesRecorded As Integer
            Public dwUser As IntPtr
            Public dwFlags As Integer
            Public dwLoops As Integer
            Public lpNext As IntPtr
            Public reserved As Integer
        End Structure

        ' ---- callbacks -----------------------------------------------------------
        Public Delegate Sub WaveInProc(ByVal hwi As IntPtr, ByVal uMsg As Integer,
                                       ByVal dwInstance As IntPtr, ByVal dwParam1 As IntPtr,
                                       ByVal dwParam2 As IntPtr)
        Public Delegate Sub WaveOutProc(ByVal hwo As IntPtr, ByVal uMsg As Integer,
                                        ByVal dwInstance As IntPtr, ByVal dwParam1 As IntPtr,
                                        ByVal dwParam2 As IntPtr)

        <StructLayout(LayoutKind.Sequential)>
        Public Structure WAVEINCAPS
            <MarshalAs(UnmanagedType.ByValArray, SizeConst:=80)>
            Public raw As Byte()
        End Structure

        <DllImport("winmm.dll")>
        Public Function waveInGetDevCaps(ByVal uDeviceID As Integer, ByRef lpCaps As WAVEINCAPS,
                                         ByVal cbCaps As Integer) As Integer
        End Function

        ''' <summary>Decodes the device name from the raw caps buffer. Some
        ''' Windows builds lay out the struct as 8 header bytes then a
        ''' single-byte (Latin-1) name; sniff and decode byte-wise.</summary>
        Public Function CapsDeviceName(ByVal caps As WAVEINCAPS) As String
            If caps.raw Is Nothing OrElse caps.raw.Length < 16 Then Return ""
            Dim start As Integer = 0
            If caps.raw(0) = &HFF AndAlso caps.raw(1) = &HFF AndAlso
               caps.raw(2) = &HFF AndAlso caps.raw(3) = &HFF Then
                start = 8
            End If
            Dim sb As New System.Text.StringBuilder(32)
            Dim endAt As Integer = Math.Min(start + 64, caps.raw.Length - 1)
            For i As Integer = start To endAt
                Dim b As Byte = caps.raw(i)
                If b = 0 Then Exit For
                sb.Append(ChrW(CInt(b)))
            Next
            Return sb.ToString()
        End Function

        ' ---- waveOut --------------------------------------------------------------
        <DllImport("winmm.dll")>
        Public Function waveOutGetNumDevs() As Integer
        End Function

        <DllImport("winmm.dll", SetLastError:=True)>
        Public Function waveOutOpen(ByRef hwo As IntPtr, ByVal uDeviceID As Integer,
                                    ByRef lpFormat As WAVEFORMATEX, ByVal dwCallback As IntPtr,
                                    ByVal dwInstance As IntPtr, ByVal dwFlags As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveOutPrepareHeader(ByVal hwo As IntPtr, ByVal lpWaveOutHdr As IntPtr,
                                             ByVal cbWaveOutHdr As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveOutWrite(ByVal hwo As IntPtr, ByVal lpWaveOutHdr As IntPtr,
                                     ByVal cbWaveOutHdr As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveOutUnprepareHeader(ByVal hwo As IntPtr, ByVal lpWaveOutHdr As IntPtr,
                                               ByVal cbWaveOutHdr As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveOutReset(ByVal hwo As IntPtr) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveOutClose(ByVal hwo As IntPtr) As Integer
        End Function

        ' ---- waveIn ---------------------------------------------------------------
        <DllImport("winmm.dll")>
        Public Function waveInGetNumDevs() As Integer
        End Function

        <DllImport("winmm.dll", SetLastError:=True)>
        Public Function waveInOpen(ByRef hwi As IntPtr, ByVal uDeviceID As Integer,
                                   ByRef lpFormat As WAVEFORMATEX, ByVal dwCallback As IntPtr,
                                   ByVal dwInstance As IntPtr, ByVal dwFlags As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveInPrepareHeader(ByVal hwi As IntPtr, ByVal lpWaveInHdr As IntPtr,
                                            ByVal cbWaveInHdr As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveInAddBuffer(ByVal hwi As IntPtr, ByVal lpWaveInHdr As IntPtr,
                                        ByVal cbWaveInHdr As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveInStart(ByVal hwi As IntPtr) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveInStop(ByVal hwi As IntPtr) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveInReset(ByVal hwi As IntPtr) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveInUnprepareHeader(ByVal hwi As IntPtr, ByVal lpWaveInHdr As IntPtr,
                                              ByVal cbWaveInHdr As Integer) As Integer
        End Function

        <DllImport("winmm.dll")>
        Public Function waveInClose(ByVal hwi As IntPtr) As Integer
        End Function

        Public Function DescribeMmsysErr(ByVal code As Integer) As String
            Select Case code
                Case 0 : Return "no error"
                Case 2 : Return "specified device is already open"
                Case 3 : Return "specified device is not supported"
                Case 4 : Return "unable to allocate memory"
                Case 5 : Return "no device driver present"
                Case 6 : Return "specified device is already allocated"
                Case 7 : Return "unknown error"
                Case 11 : Return "invalid flag passed"
                Case 26 : Return "invalid parameter"
                Case 27 : Return "handle is invalid"
                Case 32 : Return "buffer size error"
                Case Else : Return "MMSYSERR " & code
            End Select
        End Function

    End Module

End Namespace
