Option Strict On
Option Explicit On

Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Threading

''' <summary>
''' Hardware end-to-end run: opens the real audio devices, records ~1.25 s of
''' microphone on ch1 (1 s count-in first), stores the take, plays it back,
''' does the same briefly on ch2, verifies sidechain and the master bus,
''' and exercises the REAL save pipeline for both channels. Writes
''' autotest.txt.
''' </summary>
Namespace Looper

    Friend Module AutoTest

        Public Function Run() As Boolean
            Dim lines As New List(Of String)()
            Dim pass As Boolean = True
            Dim created As New List(Of String)()
            Try
                Dim marker As String = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "autotest.txt")
                System.IO.File.WriteAllText(marker, "START " & DateTime.Now.ToString("HH:mm:ss") & vbCrLf)
                Dim engine As New AudioEngine()
                Dim err As String = engine.Open()
                If err IsNot Nothing Then
                    lines.Add("FAIL open: " & err)
                    File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "autotest.txt"), lines)
                    Return False
                End If
                lines.Add("PASS devices opened (in=" & engine.HasInput.ToString() & ")")

                If engine.InputDeviceCount > 0 Then
                    engine.SetInputDevice(0)
                    lines.Add("PASS input device selected: " & engine.InputDeviceName(0))
                End If

                Dim saved As New List(Of String)()
                AddHandler engine.LoopSaved,
                    Sub(ch As Integer, fileName As String, sizeBytes As Long)
                        SyncLock saved
                            saved.Add(fileName)
                        End SyncLock
                    End Sub

                ' ---- ch1: count-in then capture -------------------------------------
                engine.BeginRecording(0)
                If engine.GetState(0) <> LooperState.Armed Then
                    lines.Add("FAIL ch1 BeginRecording did not arm")
                    pass = False
                Else
                    lines.Add("PASS ch1 armed (remaining " & engine.ArmedRemainingMs(0).ToString() & " ms)")
                End If
                Thread.Sleep(1300)
                If engine.GetState(0) <> LooperState.Recording Then
                    lines.Add("FAIL ch1 count-in did not start capture (state=" & engine.GetState(0).ToString() & ")")
                    pass = False
                Else
                    lines.Add("PASS ch1 count-in finished, capturing")
                End If

                Dim waited As Integer = 0
                While engine.RecordedSeconds(0) < 1.0 AndAlso waited < 5000
                    Thread.Sleep(100)
                    waited += 100
                End While
                Dim recSecs As Single = engine.RecordedSeconds(0)
                If recSecs >= 1.0 Then
                    lines.Add(String.Format("PASS ch1 captured {0:F2}s from microphone", recSecs))
                Else
                    lines.Add(String.Format("FAIL ch1 capture: only {0:F2}s of data arrived", recSecs))
                    pass = False
                End If

                engine.EndRecording(0)
                Thread.Sleep(300)
                Dim loopSecs As Single = engine.LoopSeconds(0)
                If engine.GetState(0) = LooperState.Stopped AndAlso loopSecs > 0.5 Then
                    lines.Add(String.Format("PASS ch1 take stored ({0:F2}s after 0.25 s stop-trim), not auto-playing",
                                            loopSecs))
                Else
                    lines.Add("FAIL ch1 after stop: state=" & engine.GetState(0).ToString() &
                              " loopSeconds=" & loopSecs.ToString())
                    pass = False
                End If

                ' ---- play / pause -----------------------------------------------------
                engine.Play(0)
                Thread.Sleep(400)
                If engine.GetState(0) = LooperState.Playing Then
                    lines.Add("PASS ch1 PLAY started looping")
                Else
                    lines.Add("FAIL ch1 PLAY did not start")
                    pass = False
                End If
                engine.StopLoop(0)
                Thread.Sleep(200)
                If engine.GetState(0) = LooperState.Stopped Then
                    lines.Add("PASS ch1 STOP paused playback, take kept")
                Else
                    lines.Add("FAIL ch1 STOP did not pause")
                    pass = False
                End If

                ' ---- ch2: same flow, shorter ------------------------------------------
                engine.BeginRecording(1)
                Thread.Sleep(1400)
                If engine.GetState(1) <> LooperState.Recording Then
                    lines.Add("FAIL ch2 count-in/capture (state=" & engine.GetState(1).ToString() & ")")
                    pass = False
                Else
                    lines.Add("PASS ch2 count-in finished, capturing")
                End If
                Thread.Sleep(400)
                engine.EndRecording(1)
                Thread.Sleep(300)
                engine.Play(1)
                Thread.Sleep(300)
                If engine.GetState(1) = LooperState.Playing Then
                    lines.Add("PASS ch2 recorded, stored and playing")
                Else
                    lines.Add("FAIL ch2 flow (state=" & engine.GetState(1).ToString() & ")")
                    pass = False
                End If

                ' ---- sidechain selection roundtrip ------------------------------------
                engine.SetSidechain(0, 1)
                If engine.SidechainOf(0) = 1 Then
                    lines.Add("PASS sidechain ch1 -> ch2 selectable")
                Else
                    lines.Add("FAIL sidechain did not stick")
                    pass = False
                End If
                engine.SetSidechain(0, -1)

                ' ---- master distortion toggle round-trip --------------------------------
                engine.StopAll()
                Thread.Sleep(200)
                If engine.GetState(0) <> LooperState.Stopped OrElse engine.GetState(1) <> LooperState.Stopped Then
                    lines.Add("FAIL StopAll left channels running")
                    pass = False
                Else
                    lines.Add("PASS ESC/StopAll stopped both channels")
                End If
                engine.SetMasterDistortion(True)
                Dim mdOn As Boolean = engine.MasterDistort()
                engine.SetMasterDistortion(False)
                If mdOn AndAlso Not engine.MasterDistort() Then
                    lines.Add("PASS master distortion toggle round-trips")
                Else
                    lines.Add("FAIL master distortion toggle stuck")
                    pass = False
                End If

                ' ---- saves -------------------------------------------------------------
                Dim saveWaited As Integer = 0
                While saveWaited < 20000
                    Dim n As Integer
                    SyncLock saved
                        n = saved.Count
                    End SyncLock
                    If n >= 2 Then Exit While
                    Thread.Sleep(200)
                    saveWaited += 200
                End While
                Dim files As String()
                SyncLock saved
                    files = saved.ToArray()
                End SyncLock
                Dim hasCh1 As Boolean = False
                Dim hasCh2 As Boolean = False
                For Each f As String In files
                    created.Add(f)
                    If Path.GetFileName(f).StartsWith("ch1.", StringComparison.OrdinalIgnoreCase) Then hasCh1 = True
                    If Path.GetFileName(f).StartsWith("ch2.", StringComparison.OrdinalIgnoreCase) Then hasCh2 = True
                Next
                If hasCh1 AndAlso hasCh2 Then
                    lines.Add("PASS takes saved for both channels (" & files.Length.ToString() & " files)")
                Else
                    lines.Add("FAIL missing saves ch1=" & hasCh1.ToString() & " ch2=" & hasCh2.ToString())
                    pass = False
                End If

                ' ---- master recorder ----------------------------------------------------
                engine.BeginMasterRecord()
                engine.Play(0)
                Thread.Sleep(600)
                engine.EndMasterRecord()
                engine.Play(0)
                Dim mSaved As New List(Of String)()
                AddHandler engine.MasterSaved,
                    Sub(fileName As String, sizeBytes As Long)
                        SyncLock mSaved
                            mSaved.Add(fileName)
                        End SyncLock
                    End Sub
                Thread.Sleep(1500)
                Dim mHas As Boolean = False
                SyncLock mSaved
                    If mSaved.Count > 0 Then mHas = True
                End SyncLock
                If mHas Then
                    Dim f As String
                    SyncLock mSaved
                        f = mSaved(0)
                    End SyncLock
                    created.Add(f)
                    lines.Add("PASS master take saved: " & Path.GetFileName(f))
                Else
                    lines.Add("FAIL no master take was saved")
                    pass = False
                End If
                ' the master folder exists
                Dim mdir As String = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mastersex")
                If Directory.Exists(mdir) Then
                    lines.Add("PASS mastersex folder present")
                Else
                    lines.Add("FAIL mastersex folder missing")
                    pass = False
                End If

                engine.Close()
                lines.Add("PASS engine closed cleanly")
            Catch ex As Exception
                lines.Add("FAIL exception: " & ex.Message)
                pass = False
            End Try

            ' remove the takes created by this run
            For Each f As String In created
                Try
                    If File.Exists(f) Then File.Delete(f)
                Catch ex As Exception
                End Try
            Next

            lines.Add("RESULT " & If(pass, "PASS", "FAIL"))
            File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "autotest.txt"), lines)
            Return pass
        End Function

    End Module

End Namespace