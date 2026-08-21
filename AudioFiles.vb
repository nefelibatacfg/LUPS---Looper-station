Option Strict On
Option Explicit On

Imports System
Imports System.Diagnostics
Imports System.IO
Imports System.Text

''' <summary>
''' Disk helpers for the saved takes: a minimal mono 16-bit WAV writer and a
''' thin wrapper around the bundled lame.exe for low-bitrate MP3 encoding.
''' </summary>
Namespace Looper

    Friend Module AudioFiles

        ''' <summary>Writes count mono 16-bit PCM samples (from floats in -1..1) as WAV.</summary>
        Public Sub WriteWav(ByVal path As String, ByVal samples As Single(), ByVal count As Integer)
            Using fs As New FileStream(path, FileMode.Create)
                Using bw As New BinaryWriter(fs)
                    Dim dataBytes As Integer = count * 2
                    bw.Write(Encoding.ASCII.GetBytes("RIFF"))
                    bw.Write(CInt(36 + dataBytes))
                    bw.Write(Encoding.ASCII.GetBytes("WAVE"))
                    bw.Write(Encoding.ASCII.GetBytes("fmt "))
                    bw.Write(CInt(16))
                    bw.Write(CShort(1))                  ' PCM
                    bw.Write(CShort(1))                  ' mono
                    bw.Write(AudioEngine.SampleRate)
                    bw.Write(AudioEngine.SampleRate * 2) ' byte rate
                    bw.Write(CShort(2))                  ' block align
                    bw.Write(CShort(16))                 ' bits per sample
                    bw.Write(Encoding.ASCII.GetBytes("data"))
                    bw.Write(dataBytes)
                    For i As Integer = 0 To count - 1
                        Dim v As Single = samples(i)
                        If v > 1.0F Then v = 1.0F
                        If v < -1.0F Then v = -1.0F
                        bw.Write(CShort(Math.Truncate(CDbl(v) * 32000.0)))
                    Next
                End Using
            End Using
        End Sub

        ''' <summary>
        ''' Low-quality MP3: mono, resampled to 22.05 kHz, MPEG-2 Layer III at
        ''' 24 kbps (~3 KB per second of audio). Returns True on success.
        ''' </summary>
        Public Function EncodeMp3(ByVal lamePath As String, ByVal wavPath As String,
                                  ByVal mp3Path As String) As Boolean
            If Not File.Exists(lamePath) Then Return False
            Dim psi As New ProcessStartInfo()
            psi.FileName = lamePath
            psi.Arguments = "--silent --noreplaygain -q 9 -m m --resample 22050 -b 24 """ &
                wavPath & """ """ & mp3Path & """"
            psi.UseShellExecute = False
            psi.CreateNoWindow = True
            psi.RedirectStandardOutput = True
            psi.RedirectStandardError = True
            Try
                Using p As Process = Process.Start(psi)
                    If p.WaitForExit(30000) AndAlso p.ExitCode = 0 Then
                        Return File.Exists(mp3Path) AndAlso New FileInfo(mp3Path).Length > 0
                    End If
                    If Not p.HasExited Then
                        p.Kill()
                    End If
                End Using
            Catch ex As Exception
                Return False
            End Try
            Return False
        End Function

    End Module

End Namespace