Option Explicit On

Imports System
Imports System.Collections.Generic
Imports System.IO
Imports System.Threading

''' <summary>
''' Hardware-free verification of the DSP core (loop generator, crossfade,
''' pitch resampling, ring buffer) plus RIFF/WAV export. Run with the
''' /selftest argument; writes LooperStation/selftest.txt.
''' </summary>
Namespace Looper

    Friend Module SelfTest

        Private Const srate As Integer = 44100
        Private _passes As Integer = 0
        Private _fails As Integer = 0
        Private ReadOnly _reportGate As New Object()
        Private ReadOnly _reportLines As New System.Collections.Generic.List(Of String)()

        Public Function Run() As Boolean
            _passes = 0
            _fails = 0
            Dim wav As String = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_loop.wav")

            Try
                TestGeneratorBasics()
                TestDivisions()
                TestPitch()
                TestSeamContinuity()
                TestRingBuffer()
                TestSilenceConfigure()
                TestWavExport(wav)
                TestMp3Encode()
                TestSavePipeline()
                TestEffects()
                TestModulationCtl()
                TestQuantum()
                TestHellLimiter()
                TestReverb()
                TestEq()
                TestDenois()
                TestDelay()
            Catch ex As Exception
                Fail("unhandled exception: " & ex.Message & vbCrLf & ex.StackTrace)
            End Try

            Dim lines As New List(Of String)()
            lines.Add("LOOPER STATION self-test")
            lines.Add(String.Format("date   : {0:yyyy-MM-dd HH:mm:ss}", DateTime.Now))
            lines.Add(String.Format("devices: {0} output(s), {1} input(s)",
                                    Winmm.waveOutGetNumDevs(), Winmm.waveInGetNumDevs()))
            SyncLock _reportGate
                lines.AddRange(_reportLines)
            End SyncLock
            lines.Add(String.Format("result : {0} passed, {1} failed", _passes, _fails))
            If File.Exists(wav) Then
                lines.Add("wav    : " & wav & "  (" & New FileInfo(wav).Length.ToString() & " bytes)")
            End If
            File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest.txt"), lines)

            Return _fails = 0
        End Function

        ' ============================================================================

        Private Function MakeSine(ByVal freq As Double, ByVal seconds As Double) As Single()
            Dim n As Integer = CInt(Math.Floor(seconds * srate))
            Dim a As Single() = New Single(n - 1) {}
            For i As Integer = 0 To n - 1
                a(i) = CSng(0.5 * Math.Sin(2.0 * Math.PI * freq * CDbl(i) / CDbl(srate)))
            Next
            Return a
        End Function

        Private Function EstimateFreqHz(ByVal a As Single(), ByVal start As Integer, ByVal n As Integer) As Double
            ' Zero-crossing rate over the window.
            Dim crossings As Integer = 0
            For i As Integer = start + 1 To start + n - 1
                If (a(i - 1) < 0.0F AndAlso a(i) >= 0.0F) OrElse
                   (a(i - 1) >= 0.0F AndAlso a(i) < 0.0F) Then
                    crossings += 1
                End If
            Next
            Return CDbl(crossings) / 2.0 / (CDbl(n) / CDbl(srate))
        End Function

        Private Sub ExpectFreq(ByVal gen As LoopGenerator, ByVal label As String,
                               ByVal expected As Double, ByVal tol As Double)
            Dim out() As Single = New Single(srate - 1) {}
            gen.Reset()
            gen.Read(out, srate)
            Dim f As Double = EstimateFreqHz(out, 1000, srate - 1000)
            If Math.Abs(f - expected) <= tol Then
                Pass(String.Format("{0}: {1:F1} Hz (expected ~{2:F1})", label, f, expected))
            Else
                Fail(String.Format("{0}: got {1:F1} Hz, expected ~{2:F1}", label, f, expected))
            End If
        End Sub

        Private Sub TestGeneratorBasics()
            Dim sine As Single() = MakeSine(220.0, 5.0)
            Dim gen As New LoopGenerator()
            gen.Configure(sine, 0, sine.Length, 441, 0)
            If gen.CycleSamples = sine.Length - 441 Then
                Pass("cycle length = full length - crossfade (" & gen.CycleSamples.ToString() & ")")
            Else
                Fail("cycle length wrong: " & gen.CycleSamples.ToString())
            End If
            ExpectFreq(gen, "div 1/1 pitch 0", 220.0, 3.0)
        End Sub

        Private Sub TestDivisions()
            Dim sine As Single() = MakeSine(220.0, 5.0)
            For Each div As Integer In {4, 8, 16, 32}
                Dim gen As New LoopGenerator()
                gen.Configure(sine, 0, sine.Length \ div, 441, 0)
                Dim expectedLen As Integer = sine.Length \ div
                If gen.CycleSamples <> expectedLen - 441 Then
                    Fail("div 1/" & div.ToString() & " cycle length " & gen.CycleSamples.ToString() &
                         " != " & (expectedLen - 441).ToString())
                Else
                    Pass("div 1/" & div.ToString() & " cycle = " & gen.CycleSamples.ToString() & " samples")
                End If
                ExpectFreq(gen, "div 1/" & div.ToString() & " pitch 0", 220.0, 6.0)
            Next
        End Sub

        Private Sub TestPitch()
            Dim sine As Single() = MakeSine(220.0, 5.0)
            Dim gen As New LoopGenerator()
            gen.Configure(sine, 0, sine.Length, 441, 12)
            ExpectFreq(gen, "pitch +12 (x2)", 440.0, 8.0)
            gen.SetPitch(-12)
            ExpectFreq(gen, "pitch -12 (x0.5)", 110.0, 3.0)
            gen.SetPitch(24)
            ExpectFreq(gen, "pitch +24 (x4)", 880.0, 16.0)
            gen.SetPitch(-24)
            ExpectFreq(gen, "pitch -24 (x0.25)", 55.0, 3.0)
            gen.SetPitch(7)
            ExpectFreq(gen, "pitch +7 (x1.498)", 220.0 * Math.Pow(2.0, 7.0 / 12.0), 10.0)
        End Sub

        Private Sub TestSeamContinuity()
            ' A hard loop seam would show a large adjacent-sample jump at the
            ' wrap point; the crossfade must keep every transition small.
            Dim sine As Single() = MakeSine(330.0, 3.0)
            Dim gen As New LoopGenerator()
            gen.Configure(sine, 0, sine.Length \ 4, 441, 0)
            Dim cyc As Integer = gen.CycleSamples
            Dim buf As New List(Of Single)()
            Dim chunk As Single() = New Single(cyc - 1) {}
            gen.Reset()
            gen.Read(chunk, cyc)
            buf.AddRange(chunk)
            gen.Read(chunk, cyc)
            buf.AddRange(chunk)
            Dim samples As Single() = buf.ToArray()

            Dim maxJump As Single = 0.0F
            Dim maxJumpAt As Integer = -1
            For i As Integer = 1 To samples.Length - 1
                Dim d As Single = Math.Abs(samples(i) - samples(i - 1))
                If d > maxJump Then
                    maxJump = d
                    maxJumpAt = i
                End If
            Next
            ' 330 Hz sine slew: 2*pi*330/44100*0.5 ~= 0.0235. Anything over 0.08
            ' indicates a hard seam break.
            If maxJump < 0.08F Then
                Pass("seam continuity OK (max adjacent jump " & maxJump.ToString("0.0000") & " @ sample " &
                     maxJumpAt.ToString() & ")")
            Else
                Fail("SEAM JUMP " & maxJump.ToString("0.0000") & " @ sample " & maxJumpAt.ToString() &
                     " - crossfade broken")
            End If

            ' Every cycle must be identical when pitch = 0 (periodic output).
            Dim ok As Boolean = True
            For i As Integer = 0 To cyc - 1
                If Math.Abs(samples(i) - samples(i + cyc)) > 0.0001F Then
                    ok = False
                    Exit For
                End If
            Next
            If ok Then
                Pass("cycles identical across wrap (periodic)")
            Else
                Fail("cycles differ across wrap - not periodic")
            End If
        End Sub

        Private Sub TestRingBuffer()
            Dim ring As New FloatRing(50)
            Dim push As Single() = New Single(99) {}
            For i As Integer = 0 To 99
                push(i) = CSng(i)
            Next
            ring.Push(push, 100)   ' capacity 50 -> keeps the last 50 (50..99)
            Dim out As Single() = New Single(19) {}
            ring.Pop(out, 20)
            Dim ok As Boolean = True
            For i As Integer = 0 To 19
                If out(i) <> CSng(50 + i) Then ok = False
            Next
            If ok Then
                Pass("ring keeps newest when overflowing")
            Else
                Fail("ring overflow handling wrong (first=" & out(0).ToString() & ")")
            End If

            Dim rest As Single() = New Single(49) {}
            ring.Pop(rest, 50)
            ok = out(19) = 69.0F AndAlso rest(0) = 70.0F AndAlso rest(29) = 99.0F AndAlso rest(30) = 0.0F
            If ok Then
                Pass("ring pop drains order and pads silence")
            Else
                Fail("ring pop/underrun wrong")
            End If
        End Sub

        Private Sub TestSilenceConfigure()
            Dim gen As New LoopGenerator()
            gen.Configure(Nothing, 0, 1, 441, 0)
            Dim out As Single() = New Single(999) {}
            gen.Read(out, 1000)
            Dim silent As Boolean = True
            For i As Integer = 0 To 999
                If out(i) <> 0.0F Then silent = False
            Next
            If silent Then
                Pass("generator outputs silence without a loop")
            Else
                Fail("generator produced sound without a loop")
            End If
        End Sub

        Private Sub TestWavExport(ByVal path As String)
            Dim sine As Single() = MakeSine(220.0, 5.0)
            Dim gen As New LoopGenerator()
            gen.Configure(sine, 0, sine.Length, 441, 0)   ' full loop, no pitch
            Dim dur As Double = CDbl(gen.CycleSamples) / CDbl(srate) * 2.0  ' two cycles
            Dim n As Integer = CInt(Math.Floor(dur * srate))
            Dim out As Single() = New Single(n - 1) {}
            gen.Reset()
            gen.Read(out, n)

            Using fs As New FileStream(path, FileMode.Create)
                Using bw As New BinaryWriter(fs)
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"))
                    bw.Write(CInt(36 + n * 2))
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"))
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "))
                    bw.Write(CInt(16))
                    bw.Write(CShort(1))      ' PCM
                    bw.Write(CShort(1))      ' mono
                    bw.Write(srate)
                    bw.Write(srate * 2)         ' byte rate
                    bw.Write(CShort(2))      ' block align
                    bw.Write(CShort(16))     ' bits
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("data"))
                    bw.Write(n * 2)
                    For i As Integer = 0 To n - 1
                        Dim v As Single = out(i)
                        If v > 1.0F Then v = 1.0F
                        If v < -1.0F Then v = -1.0F
                        bw.Write(CShort(Math.Truncate(CDbl(v) * 32000.0)))
                    Next
                End Using
            End Using
            If File.Exists(path) AndAlso New FileInfo(path).Length = 44 + n * 2 Then
                Pass("wav export " & path & " (" & n.ToString() & " samples)")
            Else
                Fail("wav export wrong size")
            End If
        End Sub

        Private Sub TestMp3Encode()
            Dim lamePath As String = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lame.exe")
            If Not File.Exists(lamePath) Then
                Fail("lame.exe not bundled - MP3 saving unavailable")
                Return
            End If
            Dim sine As Single() = MakeSine(220.0, 5.0)
            Dim wavPath As String = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_in.wav")
            Dim mp3Path As String = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_out.mp3")
            AudioFiles.WriteWav(wavPath, sine, sine.Length)

            Dim ok As Boolean = AudioFiles.EncodeMp3(lamePath, wavPath, mp3Path)
            Dim hasMp3 As Boolean = ok AndAlso File.Exists(mp3Path)
            If Not hasMp3 Then
                Fail("MP3 encode failed (lame exit or IO)")
                TryDelete(wavPath)
                TryDelete(mp3Path)
                Return
            End If

            Dim wavLen As Long = New FileInfo(wavPath).Length
            Dim mp3Len As Long = New FileInfo(mp3Path).Length
            If mp3Len > wavLen \ 10 Then
                Fail(String.Format("MP3 {0} bytes vs WAV {1} bytes - not low quality", mp3Len, wavLen))
            Else
                Pass(String.Format("low-quality MP3: {0} bytes (~{1:F1} KB) from {2} byte WAV",
                                   mp3Len, CDbl(mp3Len) / 1024.0, wavLen))
            End If

            ' First audio frame header: MPEG-2 Layer III, 24 kbps, 22050 Hz, mono.
            ' (LAME may write a Xing/Info tag frame first, so scan the head of the file.)
            Dim foundOk As Boolean = False
            Using fs As New FileStream(mp3Path, FileMode.Open, FileAccess.Read)
                Dim buf(8191) As Byte
                Dim got As Integer = fs.Read(buf, 0, buf.Length)
                For i As Integer = 0 To got - 4
                    If buf(i) = &HFF AndAlso (CInt(buf(i + 1)) And &HE0) = &HE0 Then
                        Dim v As Integer = CInt(buf(i + 1)) And &H18
                        Dim l As Integer = CInt(buf(i + 1)) And &H06
                        Dim br As Integer = (CInt(buf(i + 2)) >> 4)
                        Dim srate As Integer = ((CInt(buf(i + 2)) >> 2) And 3)
                        If v = &H10 AndAlso l = &H02 AndAlso br = 3 AndAlso srate = 0 Then
                            foundOk = True
                            Exit For
                        End If
                    End If
                Next
            End Using
            If foundOk Then
                Pass("MP3 frame header: MPEG-2 Layer III @ 24 kbps / 22050 Hz mono")
            Else
                Fail("no valid MPEG-2 Layer III 24 kbps / 22050 Hz frame found in MP3 head")
            End If

            ' Frame sync count sanity: a 5 s / 22050 Hz mono take is ~192 frames.
            Dim syncCount As Integer = 0
            Using fs As New FileStream(mp3Path, FileMode.Open, FileAccess.Read)
                Dim prev As Integer = -1
                Dim b As Integer = fs.ReadByte()
                While b >= 0
                    If prev = &HFF AndAlso (b And &HE0) = &HE0 Then syncCount += 1
                    prev = b
                    b = fs.ReadByte()
                End While
            End Using
            If syncCount >= 100 Then
                Pass("frame syncs: " & syncCount.ToString() & " (5 s take)")
            Else
                Fail("frame syncs: " & syncCount.ToString() & " - too few, corrupt stream")
            End If

            TryDelete(wavPath)
            TryDelete(mp3Path)
        End Sub

        Private Sub TestSavePipeline()
            Dim engine As New AudioEngine()
            Dim done As New ManualResetEvent(False)
            Dim savedFiles As New List(Of String)()
            AddHandler engine.LoopSaved,
                Sub(ch As Integer, fileName As String, sizeBytes As Long)
                    SyncLock savedFiles
                        savedFiles.Add(fileName)
                    End SyncLock
                    done.Set()
                End Sub

            engine.SetLoopForTest(0, MakeSine(220.0, 3.0))
            If Not done.WaitOne(60000) Then
                Fail("save pipeline timeout on ch1 take")
                Return
            End If
            done.Reset()
            engine.SetLoopForTest(1, MakeSine(440.0, 2.0))
            If Not done.WaitOne(60000) Then
                Fail("save pipeline timeout on ch2 take")
                Return
            End If

            Dim names As String()
            SyncLock savedFiles
                names = savedFiles.ToArray()
            End SyncLock
            If names.Length <> 2 Then
                Fail("expected 2 saved takes, got " & names.Length.ToString())
            Else
                Dim f1 As String = Path.GetFileName(names(0))
                Dim f2 As String = Path.GetFileName(names(1))
                Dim okPrefix As Boolean = f1.StartsWith("ch1.", StringComparison.OrdinalIgnoreCase) AndAlso
                                          f2.StartsWith("ch2.", StringComparison.OrdinalIgnoreCase)
                Dim okExt As Boolean = Path.GetExtension(f1).ToLowerInvariant() = ".mp3" AndAlso
                                       Path.GetExtension(f2).ToLowerInvariant() = ".mp3"
                Dim n1 As Integer = TakeNumber(f1, "ch1.")
                Dim n2 As Integer = TakeNumber(f2, "ch2.")
                Dim okSize As Boolean = True
                For Each f As String In names
                    If Not File.Exists(f) OrElse New FileInfo(f).Length < 1000 Then okSize = False
                Next
                If okPrefix AndAlso okExt AndAlso n1 > 0 AndAlso n2 > 0 AndAlso okSize Then
                    Pass("save pipeline: " & f1 & " + " & f2 & " in Loops, valid MP3s")
                Else
                    Fail("save pipeline output wrong: " & f1 & "," & f2 &
                         " extOk=" & okExt.ToString() & " sizeOk=" & okSize.ToString())
                End If
            End If

            ' Remove only the takes this test created.
            For Each f As String In names
                TryDelete(f)
            Next
        End Sub

        Private Function TakeNumber(ByVal fileName As String, ByVal prefix As String) As Integer
            ' expects "ch<N>.<k>.mp3" with the given prefix -> returns k, or -1
            If Not fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) Then Return -1
            Dim rest As String = fileName.Substring(prefix.Length)
            Dim dot As Integer = rest.IndexOf("."c)
            If dot <= 0 Then Return -1
            Dim v As Integer = 0
            If Integer.TryParse(rest.Substring(0, dot), v) Then Return v
            Return -1
        End Function

        Private Sub TestEffects()
            ' ---- distortion: saturates to a soft clip -------------------------------
            Dim s(999) As Single
            For i As Integer = 0 To 999
                s(i) = 0.9F
            Next
            AudioEngine.ApplyDistortion(s, 1000, AudioEngine.DistortionDrive)
            Dim smax As Single = 0.0F
            For i As Integer = 0 To 999
                If Math.Abs(s(i)) > smax Then smax = Math.Abs(s(i))
            Next
            If smax > 0.99F AndAlso smax <= 1.001F Then
                Pass("distortion soft-clips towards full scale (" & smax.ToString("0.0000") & ")")
            Else
                Fail("distortion level wrong: " & smax.ToString("0.0000"))
            End If

            ' ---- lowpass 12 / 24: pass bass, kill 10 kHz ----------------------------
            Dim lp12 As New Biquad(AudioEngine.FilterFreq, 0.7071068, AudioEngine.SampleRate)
            Dim lp24 As New Lowpass24(AudioEngine.FilterFreq, AudioEngine.SampleRate)
            Dim hi As Single() = MakeSine(10000.0, 0.3)
            Dim lo As Single() = MakeSine(100.0, 0.3)
            Dim outHi As Single() = New Single(hi.Length - 1) {}
            Dim outLo As Single() = New Single(lo.Length - 1) {}
            For i As Integer = 0 To hi.Length - 1
                outHi(i) = lp12.Process(hi(i))
            Next
            For i As Integer = 0 To lo.Length - 1
                outLo(i) = lp12.Process(lo(i))
            Next
            Dim skip14 As Integer = Math.Min(hi.Length \ 2, hi.Length)
            Dim ratio12 As Double = RmsAfter(outHi, skip14) / Math.Max(1.0E-9, RmsAfter(outLo, skip14))
            lp24.Reset()
            For i As Integer = 0 To hi.Length - 1
                outHi(i) = lp24.Process(hi(i))
            Next
            For i As Integer = 0 To lo.Length - 1
                outLo(i) = lp24.Process(lo(i))
            Next
            Dim ratio24 As Double = RmsAfter(outHi, skip14) / Math.Max(1.0E-9, RmsAfter(outLo, skip14))
            Dim passLo As Double = RmsAfter(outLo, skip14) / 0.3535533  ' 0.5 amp sine rms
            If ratio12 < 0.05 Then
                Pass(String.Format("LOW12 attenuates 10 kHz to {0:P1} of the 100 Hz level", ratio12))
            Else
                Fail("LOW12 too weak: ratio " & ratio12.ToString("0.000"))
            End If
            If ratio24 < 0.005 Then
                Pass(String.Format("LOW24 attenuates 10 kHz to {0:P1} of the 100 Hz level", ratio24))
            Else
                Fail("LOW24 too weak: ratio " & ratio24.ToString("0.0000"))
            End If
            If passLo > 0.85 AndAlso passLo < 1.05 Then
                Pass("LOW filters pass 100 Hz untouched")
            Else
                Fail("LOW filters load the passband: " & passLo.ToString("0.000"))
            End If

            ' ---- highpass 12 / 24: pass 10 kHz, kill 100 Hz ---------------------------
            Dim hp12 As New Biquad(AudioEngine.FilterFreq, 0.7071068, AudioEngine.SampleRate, True)
            Dim hp24 As New Highpass24(AudioEngine.FilterFreq, AudioEngine.SampleRate)
            Dim hi2 As Single() = MakeSine(10000.0, 0.3)
            Dim lo2 As Single() = MakeSine(100.0, 0.3)
            Dim outHi2 As Single() = New Single(hi2.Length - 1) {}
            Dim outLo2 As Single() = New Single(lo2.Length - 1) {}
            For i As Integer = 0 To hi2.Length - 1
                outHi2(i) = hp12.Process(hi2(i))
            Next
            For i As Integer = 0 To lo2.Length - 1
                outLo2(i) = hp12.Process(lo2(i))
            Next
            Dim rat12 As Double = RmsAfter(outHi2, skip14) / Math.Max(1.0E-9, RmsAfter(outLo2, skip14))
            hp24.Reset()
            For i As Integer = 0 To hi2.Length - 1
                outHi2(i) = hp24.Process(hi2(i))
            Next
            For i As Integer = 0 To lo2.Length - 1
                outLo2(i) = hp24.Process(lo2(i))
            Next
            Dim rat24 As Double = RmsAfter(outHi2, skip14) / Math.Max(1.0E-9, RmsAfter(outLo2, skip14))
            If rat12 > 20.0 Then
                Pass(String.Format("HIGH12 passes 10 kHz at {0:F0}x the 100 Hz level", rat12))
            Else
                Fail("HIGH12 too weak: ratio " & rat12.ToString("0.0"))
            End If
            If rat24 > 200.0 Then
                Pass(String.Format("HIGH24 passes 10 kHz at {0:F0}x the 100 Hz level", rat24))
            Else
                Fail("HIGH24 too weak: ratio " & rat24.ToString("0.0"))
            End If

            ' ---- live cutoff retune: raising the cut eats more mid band ----------------
            hp12.SetFreq(3000.0)
            Dim mid1 As Single() = MakeSine(1000.0, 0.3)
            Dim o1 As Single() = New Single(mid1.Length - 1) {}
            For i As Integer = 0 To mid1.Length - 1
                o1(i) = hp12.Process(mid1(i))
            Next
            Dim r3k As Double = RmsAfter(o1, skip14)
            hp12.SetFreq(400.0)
            For i As Integer = 0 To mid1.Length - 1
                o1(i) = hp12.Process(mid1(i))
            Next
            Dim r400 As Double = RmsAfter(o1, skip14)
            If r3k < r400 * 0.5 Then
                Pass("SetFreq retunes the highpass live (1 kHz: cut3000 < cut400)")
            Else
                Fail("SetFreq retune ineffective: " & r3k.ToString("0.000") & " vs " & r400.ToString("0.000"))
            End If
        End Sub

        Private Sub TestModulationCtl()
            Dim eng As New AudioEngine()
            eng.SetFlange(0, True)
            eng.SetTremolo(0, True)
            eng.SetCrush(1, True)
            eng.SetMasterHigh12(True)
            eng.SetMasterHigh24(True)
            eng.SetMasterCut(3000.0F)
            Dim ok As Boolean = eng.FlangeOnOf(0) AndAlso eng.TremoloOnOf(0) AndAlso
                                eng.CrushOnOf(1) AndAlso eng.MasterHigh12() AndAlso
                                eng.MasterHigh24() AndAlso Math.Abs(eng.MasterCutHz() - 3000.0F) < 0.5F
            If ok Then
                Pass("modulation/FX toggles and master cut round-trip")
            Else
                Fail("modulation/FX toggle round-trip failed")
            End If
            eng.ResetAll()
            If Not eng.FlangeOnOf(0) AndAlso Not eng.MasterHigh12() AndAlso
               Not eng.MasterHigh24() AndAlso Math.Abs(eng.MasterCutHz() - 1000.0F) < 0.5F Then
                Pass("ResetAll clears new FX and restores 1000 Hz cut")
            Else
                Fail("ResetAll did not clear new FX")
            End If
            eng.Close()
        End Sub

        Private Function RmsAfter(ByVal a As Single(), ByVal start As Integer) As Double
            Dim sum As Double = 0.0
            If start >= a.Length Then Return 0.0
            For i As Integer = start To a.Length - 1
                sum += CDbl(a(i)) * CDbl(a(i))
            Next
            Return Math.Sqrt(sum / CDbl(a.Length - start))
        End Function

        Private Sub TestQuantum()
            Dim okDown As Boolean = True
            Dim okUp As Boolean = True
            Dim okFull As Boolean = True
            Dim okOff As Boolean = True
            Dim sawNegFull As Boolean = False
            Dim sawPosFull As Boolean = False
            For i As Integer = 0 To 499
                Dim d As Integer = AudioEngine.RollQuantOffset(True, False, False)
                If d < -24 OrElse d > 0 Then okDown = False
                Dim u As Integer = AudioEngine.RollQuantOffset(False, True, False)
                If u < 0 OrElse u > 24 Then okUp = False
                Dim f As Integer = AudioEngine.RollQuantOffset(False, False, True)
                If f < -24 OrElse f > 24 Then okFull = False
                If AudioEngine.RollQuantOffset(False, False, False) <> 0 Then okOff = False
                If f < 0 Then sawNegFull = True
                If f > 0 Then sawPosFull = True
            Next
            If okDown AndAlso okUp AndAlso okFull AndAlso okOff AndAlso sawNegFull AndAlso sawPosFull Then
                Pass("quantum rolls: QDOWN -24..0, QUP 0..+24, QUANTUM -24..+24 (both halves seen)")
            Else
                Fail("quantum range violated: down=" & okDown.ToString() & " up=" & okUp.ToString() &
                     " full=" & okFull.ToString() & " off=" & okOff.ToString() &
                     " negFull=" & sawNegFull.ToString() & " posFull=" & sawPosFull.ToString())
            End If
        End Sub

        Private Sub TestHellLimiter()
            ' hell: hard clip + noise on any input
            Dim h(999) As Single
            For i As Integer = 0 To 999
                h(i) = 5.0F
            Next
            AudioEngine.ApplyHell(h, 1000)
            Dim hmax As Single = 0.0F
            For i As Integer = 0 To 999
                If Math.Abs(h(i)) > hmax Then hmax = Math.Abs(h(i))
            Next
            If hmax <= 1.05F AndAlso hmax >= 0.75F Then
                Pass("HELL hard-clips and injects noise (max " & hmax.ToString("0.000") & ")")
            Else
                Fail("HELL output out of range: " & hmax.ToString("0.000"))
            End If
            Dim nz(999) As Single
            AudioEngine.ApplyHell(nz, 1000)     ' silence in, noise out
            Dim nmax As Single = 0.0F
            For i As Integer = 0 To 999
                If Math.Abs(nz(i)) > nmax Then nmax = Math.Abs(nz(i))
            Next
            If nmax > 0.05F Then
                Pass("HELL adds audible noise to silence (" & nmax.ToString("0.000") & ")")
            Else
                Fail("HELL noise too quiet: " & nmax.ToString("0.000"))
            End If

            ' limiter: big inputs squeezed under the ceiling, quiet inputs untouched
            Dim l(999) As Single
            For i As Integer = 0 To 999
                l(i) = 1.0F
            Next
            AudioEngine.ApplyLimiter(l, 1000)
            Dim lmax As Single = 0.0F
            For i As Integer = 0 To 999
                If Math.Abs(l(i)) > lmax Then lmax = Math.Abs(l(i))
            Next
            Dim q(99) As Single
            For i As Integer = 0 To 99
                q(i) = 0.1F
            Next
            AudioEngine.ApplyLimiter(q, 100)
            Dim unchanged As Boolean = q(0) = 0.1F
            If lmax <= 0.98F AndAlso lmax >= 0.9F AndAlso unchanged Then
                Pass("limiter caps at -0.2 dBFS, passes quiet levels")
            Else
                Fail("limiter wrong: max=" & lmax.ToString("0.0000") & " quiet=" & unchanged.ToString())
            End If
        End Sub

        Private Sub TestReverb()
            Dim rv As New ReverbLite()
            rv.Process(1.0F)                        ' impulse
            Dim earlyMax As Single = 0.0F
            Dim lateMax As Single = 0.0F
            For i As Integer = 0 To 9000
                Dim y As Single = rv.Process(0.0F)
                If i >= 100 AndAlso i < 3000 AndAlso Math.Abs(y) > earlyMax Then earlyMax = Math.Abs(y)
                If i >= 3000 Then
                    If Math.Abs(y) > lateMax Then lateMax = Math.Abs(y)
                End If
            Next
            If earlyMax > 0.0001F AndAlso lateMax < earlyMax Then
                Pass("reverb rings after the impulse and decays (early " &
                     earlyMax.ToString("0.0000") & " late " & lateMax.ToString("0.000000") & ")")
            Else
                Fail("reverb response wrong: early=" & earlyMax.ToString("0.000000") &
                     " late=" & lateMax.ToString("0.000000"))
            End If
        End Sub

        Private Sub TestEq()
            ' lows shelf +12 dB: 100 Hz much louder than 10 kHz
            Dim lo As Single() = MakeSine(100.0, 0.4)
            Dim hi As Single() = MakeSine(10000.0, 0.4)
            Dim skip As Integer = lo.Length \ 2
            Dim eqLo As New RbjFilter(200.0, 0.707, srate, RbjFilter.Kind.LowShelf)
            eqLo.SetGainDb(12.0F)
            Dim outLo As Single() = New Single(lo.Length - 1) {}
            Dim outZero As Single() = New Single(lo.Length - 1) {}
            Dim flat As New RbjFilter(200.0, 0.707, srate, RbjFilter.Kind.LowShelf)
            For i As Integer = 0 To lo.Length - 1
                outLo(i) = eqLo.Process(lo(i))
                outZero(i) = flat.Process(lo(i))
            Next
            Dim boost As Double = RmsAfter(outLo, skip) / Math.Max(1.0E-9, RmsAfter(outZero, skip))
            Dim eqHi As New RbjFilter(200.0, 0.707, srate, RbjFilter.Kind.LowShelf)
            eqHi.SetGainDb(12.0F)
            Dim outHi As Single() = New Single(hi.Length - 1) {}
            Dim outHi0 As Single() = New Single(hi.Length - 1) {}
            Dim flat2 As New RbjFilter(200.0, 0.707, srate, RbjFilter.Kind.LowShelf)
            For i As Integer = 0 To hi.Length - 1
                outHi(i) = eqHi.Process(hi(i))
                outHi0(i) = flat2.Process(hi(i))
            Next
            Dim hiRatio As Double = RmsAfter(outHi, skip) / Math.Max(1.0E-9, RmsAfter(outHi0, skip))
            If boost > 2.2 AndAlso hiRatio < 1.8 Then
                Pass(String.Format("EQ lows +12 dB: 100 Hz x{0:F2}, 10 kHz x{1:F2}", boost, hiRatio))
            Else
                Fail("EQ lows wrong: 100Hz=" & boost.ToString("0.00") & " 10k=" & hiRatio.ToString("0.00"))
            End If
        End Sub

        Private Sub TestDenois()
            Dim srate2 As Integer = srate
            Dim n As Integer = srate2 * 1
            Dim noise As Single() = New Single(n - 1) {}
            Dim rnd As New Random(777)
            Dim noiseRmsIn As Double = 0.0
            For i As Integer = 0 To n - 1
                noise(i) = CSng(rnd.NextDouble() * 2.0 - 1.0) * 0.1F
                noiseRmsIn += CDbl(noise(i)) * CDbl(noise(i))
            Next
            noiseRmsIn = Math.Sqrt(noiseRmsIn / CDbl(n))
            Dim dn As New ChannelDenoiser()
            For off As Integer = 0 To n - 1 Step 441
                Dim cnt As Integer = Math.Min(441, n - off)
                Dim blk(cnt - 1) As Single
                Array.Copy(noise, off, blk, 0, cnt)
                dn.ProcessBlock(blk, cnt)
                Array.Copy(blk, 0, noise, off, cnt)
            Next
            Dim noiseRmsOut As Double = 0.0
            Dim skip As Integer = srate2 \ 4
            For i As Integer = skip To n - 1
                noiseRmsOut += CDbl(noise(i)) * CDbl(noise(i))
            Next
            noiseRmsOut = Math.Sqrt(noiseRmsOut / CDbl(n - skip))
            Dim ratio As Double = 0.0
            If noiseRmsIn > 1.0E-12 Then ratio = noiseRmsOut / noiseRmsIn
            If ratio < 0.55 Then
                Pass(String.Format("denois: pure noise cut to {0:P1} of input", ratio))
            Else
                Fail("denois failed to cut noise: ratio=" & ratio.ToString("0.000"))
            End If
            ' mixed material: must stay bounded and NaN-free
            Dim mix As Single() = New Single(n - 1) {}
            For i As Integer = 0 To n - 1
                If i < 17640 Then
                Else
                    mix(i) = CSng(0.3 * Math.Sin(2.0 * Math.PI * 440.0 * i / srate2) +
                                  (rnd.NextDouble() * 2.0 - 1.0) * 0.05)
                End If
            Next
            Dim dn2 As New ChannelDenoiser()
            For off As Integer = 0 To n - 1 Step 441
                Dim cnt As Integer = Math.Min(441, n - off)
                Dim blk(cnt - 1) As Single
                Array.Copy(mix, off, blk, 0, cnt)
                dn2.ProcessBlock(blk, cnt)
                Array.Copy(blk, 0, mix, off, cnt)
            Next
            Dim mixRms As Double = 0.0
            Dim nanC As Integer = 0
            For i As Integer = skip To n - 1
                If Single.IsNaN(mix(i)) Then nanC += 1
                mixRms += CDbl(mix(i)) * CDbl(mix(i))
            Next
            mixRms = Math.Sqrt(mixRms / CDbl(n - skip))
            If nanC = 0 AndAlso mixRms < 0.5 Then
                Pass("denois: mixed material stays bounded and NaN-free (rms " & mixRms.ToString("0.000") & ")")
            Else
                Fail("denois unstable: nan=" & nanC.ToString() & " rms=" & mixRms.ToString("0.0000"))
            End If
        End Sub

        Private Sub TestDelay()
            Const Total As Integer = 9000
            Dim src As Single() = New Single(Total - 1) {}
            src(0) = 1.0F
            Dim dl As New DelayFx()
            For off As Integer = 0 To Total - 1 Step 441
                Dim cnt As Integer = Math.Min(441, Total - off)
                Dim blk(cnt - 1) As Single
                Array.Copy(src, off, blk, 0, cnt)
                dl.ProcessBlock(blk, cnt, 2000, False)
                Array.Copy(blk, 0, src, off, cnt)
            Next
            Dim okTap1 As Boolean = Math.Abs(src(2000) - 0.6F) < 0.05F
            Dim okTap2 As Boolean = Math.Abs(src(4000) - 0.33F) < 0.06F
            Dim okDecay As Boolean = src(6000) < 0.25F AndAlso src(6000) > 0.1F
            If okTap1 AndAlso okTap2 AndAlso okDecay Then
                Pass(String.Format("delay echoes at 1x/2x/3x base ({0:F2},{1:F2},{2:F2})",
                                   src(2000), src(4000), src(6000)))
            Else
                Fail("delay taps wrong: " & src(2000).ToString("0.00") & "," &
                     src(4000).ToString("0.00") & "," & src(6000).ToString("0.00"))
            End If

            Dim pp As Single() = New Single(Total - 1) {}
            pp(0) = 1.0F
            Dim dlp As New DelayFx()
            For off As Integer = 0 To Total - 1 Step 441
                Dim cnt As Integer = Math.Min(441, Total - off)
                Dim blk(cnt - 1) As Single
                Array.Copy(pp, off, blk, 0, cnt)
                dlp.ProcessBlock(blk, cnt, 2000, True)
                Array.Copy(blk, 0, pp, off, cnt)
            Next
            If pp(2000) > 0.4F AndAlso pp(4000) < 0.0F Then
                Pass("ping-pong alternates polarity across taps (" &
                     pp(2000).ToString("0.00") & " -> " & pp(4000).ToString("0.00") & ")")
            Else
                Fail("ping-pong wrong: " & pp(2000).ToString("0.00") & "," & pp(4000).ToString("0.00"))
            End If
        End Sub

        Private Sub TryDelete(ByVal path As String)
            Try
                If File.Exists(path) Then File.Delete(path)
            Catch ex As Exception
            End Try
        End Sub

        Private Sub Pass(ByVal msg As String)
            _passes += 1
            SyncLock _reportGate
                _reportLines.Add("PASS  " & msg)
            End SyncLock
            Console.WriteLine("PASS  " & msg)
        End Sub

        Private Sub Fail(ByVal msg As String)
            _fails += 1
            SyncLock _reportGate
                _reportLines.Add("FAIL  " & msg)
            End SyncLock
            Console.WriteLine("FAIL  " & msg)
        End Sub

    End Module

End Namespace
