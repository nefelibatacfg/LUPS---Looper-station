Option Strict On
Option Explicit On

Imports System
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Threading

''' <summary>
''' Two-channel looper core with a master bus. Owns the waveIn capture
''' device, the waveOut playback device, per-channel 5-second record buffers,
''' looping generators and the effect chain.
'''
''' Per channel : DISTORT with an amount wheel,
'''                plus an ADSR volume envelope retriggered every loop cycle.
''' Master bus  : DISTORT, LOW12 (12 dB/oct lowpass), LOW24
'''                (24 dB/oct lowpass) toggles, applied to the mix.
'''
''' Signal flow:
'''   mic (waveIn callback) -> any channel in Recording appends + monitors
'''   waveOut callback (WOM_DONE) ->
'''       sum( perChannel: monitor | generator, channel FX, ADSR volume )
'''       -> master FX -> envelope meter
''' All mutable state is guarded by _gate; winmm callbacks run on their own
''' threads; the effect filters only run on the playback thread.
''' </summary>
Namespace Looper

    Public Enum LooperState
        Idle          ' nothing recorded yet
        Armed         ' counting in the 1 s pre-roll before capture starts
        Recording     ' capturing microphone input
        Stopped       ' take stored, not playing
        Playing       ' looping the stored take
    End Enum

    Friend Class ChannelState
        Public State As LooperState = LooperState.Idle
        Public RecScratch As Single() = Nothing
        Public RecFill As Integer = 0
        Public LoopRef As Single() = Nothing
        Public LoopFullLen As Integer = 0
        Public LoopStartFrac As Single = 0.0F      ' loop window into the take
        Public LoopEndFrac As Single = 1.0F
        Public RepeatSpeed As Single = 1.0F        ' 0.25 (super slow) .. 8 (very fast)
        Public PitchSemis As Integer = 0
        Public Generator As New LoopGenerator()
        Public ArmStartTick As Integer = 0
        Public RecStartTick As Integer = 0
        ' effect toggles + amounts (0..1)
        Public DistortOn As Boolean = False
        Public DistortAmount As Single = 1.0F
        Public HellOn As Boolean = False
        Public ReverbOn As Boolean = False
        Public ReadOnly Reverb As New ReverbLite()
        Public DenoisOn As Boolean = False
        Public ReadOnly Denoiser As New ChannelDenoiser()
        Public DelayOn As Boolean = False
        Public DelayDiv As Integer = 4
        Public DelayPingPong As Boolean = False
        Public ReadOnly Delay As New DelayFx()
        Public FlangeOn As Boolean = False
        Public TremOn As Boolean = False
        Public CrushOn As Boolean = False
        Public FlangePhase As Double = 0.0
        Public FlangePos As Integer = 0
        Public ReadOnly FlangeBuf As Single() = New Single(4095) {}
        Public TremPhase As Double = 0.0
        Public CrushHold As Single = 0.0F
        Public CrushCount As Integer = 0
        ' quantum pitch randomizers (0.25 s sample-and-hold)
        Public QuantDown As Boolean = False
        Public QuantUp As Boolean = False
        Public QuantFull As Boolean = False
        Public QuantTimer As Double = 0.0
        Public VolumeDb As Single = 0.0F            ' -12..0
        Public SidechainSource As Integer = -1    ' -1 = off, else channel that ducks this one
        Public SidechainGain As Single = 1.0F     ' smoothed duck gain (playback thread only)
        Public LastSavedFile As String = ""
    End Class

    ''' <summary>Second-order Butterworth section (12 dB/oct used alone; two
    ''' cascaded make the 24 dB/oct LOW24/HIGH24). Supports lowpass and
    ''' highpass with live cutoff changes.</summary>
    Friend Class Biquad

        Private ReadOnly _q As Double
        Private ReadOnly _sr As Integer
        Private ReadOnly _hp As Boolean
        Private _f As Double
        Private b0 As Double
        Private b1 As Double
        Private b2 As Double
        Private a1 As Double
        Private a2 As Double
        Private z1 As Double = 0.0
        Private z2 As Double = 0.0

        Public Sub New(ByVal freq As Double, ByVal q As Double, ByVal sampleRate As Integer,
                       Optional ByVal highpass As Boolean = False)
            _q = q
            _sr = sampleRate
            _hp = highpass
            _f = freq
            Recalc()
        End Sub

        Public Sub SetFreq(ByVal freq As Double)
            If freq < 20.0 Then freq = 20.0
            If freq > CDbl(_sr) * 0.45 Then freq = CDbl(_sr) * 0.45
            _f = freq
            Recalc()
        End Sub

        Public Sub Reset()
            z1 = 0.0
            z2 = 0.0
        End Sub

        Private Sub Recalc()
            Dim w0 As Double = 2.0 * Math.PI * _f / CDbl(_sr)
            Dim cw As Double = Math.Cos(w0)
            Dim sw As Double = Math.Sin(w0)
            Dim alpha As Double = sw / (2.0 * _q)
            Dim a0 As Double = 1.0 + alpha
            If _hp Then
                b0 = (1.0 + cw) / 2.0 / a0
                b1 = -(1.0 + cw) / a0
                b2 = (1.0 + cw) / 2.0 / a0
            Else
                b0 = (1.0 - cw) / 2.0 / a0
                b1 = (1.0 - cw) / a0
                b2 = (1.0 - cw) / 2.0 / a0
            End If
            a1 = (-2.0 * cw) / a0
            a2 = (1.0 - alpha) / a0
        End Sub

        Public Function Process(ByVal x As Single) As Single
            Dim y As Double = b0 * x + z1
            z1 = b1 * x - a1 * y + z2
            z2 = b2 * x - a2 * y
            Return CSng(y)
        End Function

    End Class

    ''' <summary>Fourth-order Butterworth lowpass (24 dB/oct), two cascaded
    ''' biquads with the classic Butterworth Q values.</summary>
    Friend Class Lowpass24

        Private ReadOnly _s1 As Biquad
        Private ReadOnly _s2 As Biquad

        Public Sub New(ByVal freq As Double, ByVal sampleRate As Integer)
            _s1 = New Biquad(freq, 0.5411961, sampleRate)
            _s2 = New Biquad(freq, 1.3065630, sampleRate)
        End Sub

        Public Sub SetFreq(ByVal freq As Double)
            _s1.SetFreq(freq)
            _s2.SetFreq(freq)
        End Sub

        Public Sub Reset()
            _s1.Reset()
            _s2.Reset()
        End Sub

        Public Function Process(ByVal x As Single) As Single
            Return _s2.Process(_s1.Process(x))
        End Function

    End Class

    ''' <summary>Fourth-order Butterworth HIGHpass (24 dB/oct).</summary>
    Friend Class Highpass24

        Private ReadOnly _s1 As Biquad
        Private ReadOnly _s2 As Biquad

        Public Sub New(ByVal freq As Double, ByVal sampleRate As Integer)
            _s1 = New Biquad(freq, 0.5411961, sampleRate, True)
            _s2 = New Biquad(freq, 1.3065630, sampleRate, True)
        End Sub

        Public Sub SetFreq(ByVal freq As Double)
            _s1.SetFreq(freq)
            _s2.SetFreq(freq)
        End Sub

        Public Sub Reset()
            _s1.Reset()
            _s2.Reset()
        End Sub

        Public Function Process(ByVal x As Single) As Single
            Return _s2.Process(_s1.Process(x))
        End Function

    End Class

    ''' <summary>RBJ biquad forms: low-shelf, high-shelf and peaking (bell),
    ''' used for the master 3-band EQ. Coefficients rebuild live when the
    ''' gain changes.</summary>
    Friend Class RbjFilter

        Public Enum Kind
            LowShelf
            HighShelf
            Peak
        End Enum

        Private ReadOnly _freq As Double
        Private ReadOnly _q As Double
        Private ReadOnly _sr As Integer
        Private ReadOnly _kind As Kind
        Private _b0 As Double = 1.0
        Private _b1 As Double = 0.0
        Private _b2 As Double = 0.0
        Private _a1 As Double = 0.0
        Private _a2 As Double = 0.0
        Private _z1 As Double = 0.0
        Private _z2 As Double = 0.0
        Private _gainDb As Single = 0.0F

        Public Sub New(ByVal freq As Double, ByVal q As Double, ByVal sampleRate As Integer,
                       ByVal kind As Kind)
            _freq = freq
            _q = q
            _sr = sampleRate
            _kind = kind
            Recalc()
        End Sub

        Public Sub SetGainDb(ByVal g As Single)
            If g < -12.0F Then g = -12.0F
            If g > 12.0F Then g = 12.0F
            If Math.Abs(g - _gainDb) < 0.05F Then Return
            _gainDb = g
            Recalc()
        End Sub

        Public ReadOnly Property GainDb As Single
            Get
                Return _gainDb
            End Get
        End Property

        Private Sub Recalc()
            Dim w0 As Double = 2.0 * Math.PI * _freq / CDbl(_sr)
            Dim cw As Double = Math.Cos(w0)
            Dim sw As Double = Math.Sin(w0)
            Dim A As Double = Math.Pow(10.0, CDbl(_gainDb) / 40.0)
            Dim sqrtA As Double = Math.Sqrt(A)
            Dim a0 As Double = 1.0
            Select Case _kind
                Case Kind.LowShelf
                    Dim alpha As Double = sw * 0.7071068
                    a0 = (A + 1.0) + (A - 1.0) * cw + 2.0 * sqrtA * alpha
                    _b0 = A * ((A + 1.0) - (A - 1.0) * cw + 2.0 * sqrtA * alpha) / a0
                    _b1 = 2.0 * A * ((A - 1.0) - (A + 1.0) * cw) / a0
                    _b2 = A * ((A + 1.0) - (A - 1.0) * cw - 2.0 * sqrtA * alpha) / a0
                    _a1 = -2.0 * ((A - 1.0) + (A + 1.0) * cw) / a0
                    _a2 = ((A + 1.0) + (A - 1.0) * cw - 2.0 * sqrtA * alpha) / a0
                Case Kind.HighShelf
                    Dim alpha As Double = sw * 0.7071068
                    a0 = (A + 1.0) - (A - 1.0) * cw + 2.0 * sqrtA * alpha
                    _b0 = A * ((A + 1.0) + (A - 1.0) * cw + 2.0 * sqrtA * alpha) / a0
                    _b1 = -2.0 * A * ((A - 1.0) + (A + 1.0) * cw) / a0
                    _b2 = A * ((A + 1.0) + (A - 1.0) * cw - 2.0 * sqrtA * alpha) / a0
                    _a1 = 2.0 * ((A - 1.0) - (A + 1.0) * cw) / a0
                    _a2 = ((A + 1.0) - (A - 1.0) * cw - 2.0 * sqrtA * alpha) / a0
                Case Kind.Peak
                    Dim alpha As Double = sw / (2.0 * _q)
                    a0 = 1.0 + alpha / A
                    _b0 = (1.0 + alpha * A) / a0
                    _b1 = -2.0 * cw / a0
                    _b2 = (1.0 - alpha * A) / a0
                    _a1 = -2.0 * cw / a0
                    _a2 = (1.0 - alpha / A) / a0
            End Select
        End Sub

        Public Function Process(ByVal x As Single) As Single
            Dim y As Double = _b0 * x + _z1
            _z1 = _b1 * x - _a1 * y + _z2
            _z2 = _b2 * x - _a2 * y
            Return CSng(y)
        End Function

    End Class

    ''' <summary>Standard Schroeder reverb: six comb filters plus two
    ''' allpasses, mono, fixed (no controls yet).</summary>
    Friend Class ReverbLite

        Private Class Comb
            Public Buf As Single()
            Public Idx As Integer
            Public Feedback As Single
            Public Gain As Single
            Public Sub New(ByVal len As Integer, ByVal fb As Single, ByVal g As Single)
                Buf = New Single(len - 1) {}
                Idx = 0
                Feedback = fb
                Gain = g
            End Sub
            Public Function Process(ByVal x As Single) As Single
                Dim y As Single = Buf(Idx)
                Buf(Idx) = x + y * Feedback
                Idx = (Idx + 1) Mod Buf.Length
                Return y * Gain
            End Function
        End Class

        Private Class Allpass
            Public Buf As Single()
            Public Idx As Integer
            Public Sub New(ByVal len As Integer)
                Buf = New Single(len - 1) {}
                Idx = 0
            End Sub
            Public Function Process(ByVal x As Single) As Single
                Dim y As Single = Buf(Idx) - x
                Buf(Idx) = x + Buf(Idx) * 0.5F
                Idx = (Idx + 1) Mod Buf.Length
                Return y
            End Function
        End Class

        Private _combs As Comb()
        Private _aps As Allpass()

        Public Sub New()
            Dim lengths As Integer() = {1116, 1188, 1277, 1356, 1422, 1491}
            _combs = New Comb(lengths.Length - 1) {}
            For i As Integer = 0 To lengths.Length - 1
                _combs(i) = New Comb(lengths(i), 0.84F, 0.015F)
            Next
            _aps = New Allpass(1) {}
            _aps(0) = New Allpass(556)
            _aps(1) = New Allpass(441)
        End Sub

        ''' <summary>Wet signal for the given dry sample.</summary>
        Public Function Process(ByVal x As Single) As Single
            Dim wet As Single = 0.0F
            For i As Integer = 0 To _combs.Length - 1
                wet += _combs(i).Process(x)
            Next
            For i As Integer = 0 To _aps.Length - 1
                wet = _aps(i).Process(wet)
            Next
            Return wet
        End Function

    End Class

    Public Class AudioEngine

        Public Const SampleRate As Integer = 44100
        Public Const MaxLoopSeconds As Integer = 5
        Public Const ChannelCount As Integer = 4
        Public Const StopTrimSeconds As Single = 0.25F    ' erased from the take tail on a manual stop
        Public Const DistortionDrive As Single = 4.0F
        Public Const FilterFreq As Double = 1000.0

        Private Const BlockMs As Integer = 20
        Private Const PlayBuffers As Integer = 4
        Private Const CaptureBuffers As Integer = 6
        Private Const CrossfadeMs As Integer = 10

        Private ReadOnly _blockSamples As Integer = SampleRate * BlockMs \ 1000
        Private ReadOnly _blockBytes As Integer = _blockSamples * 2
        Private ReadOnly _crossfadeSamples As Integer = SampleRate * CrossfadeMs \ 1000
        Private ReadOnly _maxSamples As Integer = SampleRate * MaxLoopSeconds
        Private ReadOnly _hdrSize As Integer = Marshal.SizeOf(GetType(Winmm.WAVEHDR))

        ' ---- devices / callbacks ------------------------------------------------
        Private _waveInH As IntPtr = IntPtr.Zero
        Private _waveOutH As IntPtr = IntPtr.Zero
        Private _inCb As Winmm.WaveInProc
        Private _outCb As Winmm.WaveOutProc
        Private _inSlots As CaptureSlot() = Nothing
        Private _outSlots As PlaySlot() = Nothing
        Private _hasInput As Boolean = False
        Private _closing As Boolean = False
        Private _inputSwap As Boolean = False
        Private _inputNames As String() = New String() {}
        Private _currentInput As Integer = -1
        Private _inputChannels As Integer = 1

        ' ---- shared state ----------------------------------------------------------
        Private ReadOnly _gate As New Object()
        Private ReadOnly _inGate As New Object()   ' capture-side lock (avoids the swap deadlock)
        Private ReadOnly _saveGate As New Object()
        Private ReadOnly _monitor As FloatRing() = {
            New FloatRing(SampleRate * 2),
            New FloatRing(SampleRate * 2),
            New FloatRing(SampleRate * 2),
            New FloatRing(SampleRate * 2)}
        Private ReadOnly _chans As ChannelState() = {
            New ChannelState(),
            New ChannelState(),
            New ChannelState(),
            New ChannelState()}
Private _masterDistort As Boolean = False
        Private _masterHell As Boolean = False
        Private _masterLow12 As Boolean = False
        Private _masterLow24 As Boolean = False
        Private _masterHigh12 As Boolean = False
        Private _masterHigh24 As Boolean = False
        Private _masterCutHz As Double = 1000.0
        Private _masterVolumeDb As Single = 0.0F       ' -12..0
        Private ReadOnly _eqLow As New RbjFilter(200.0, 0.707, SampleRate, RbjFilter.Kind.LowShelf)
        Private ReadOnly _eqMid As New RbjFilter(1000.0, 1.0, SampleRate, RbjFilter.Kind.Peak)
        Private ReadOnly _eqHigh As New RbjFilter(4000.0, 0.707, SampleRate, RbjFilter.Kind.HighShelf)
        Private ReadOnly _masterLp12 As New Biquad(FilterFreq, 0.7071068, SampleRate)
        Private ReadOnly _masterLp24 As New Lowpass24(FilterFreq, SampleRate)
        Private ReadOnly _masterHp12 As New Biquad(FilterFreq, 0.7071068, SampleRate, True)
        Private ReadOnly _masterHp24 As New Highpass24(FilterFreq, SampleRate)
        Private _outPeak As Single = 0.0F
        Private _lastPeak(ChannelCount - 1) As Single
        Private _masterRecordBuf As Single() = New Single(SampleRate * 60 - 1) {}
        Private _masterRecFill As Integer = 0
        Private _masterRecording As Boolean = False

        ' ---- per-thread scratch (winmm callbacks never overlap on one thread) -------
        Private _scratchIn As Single()
        Private _scratchOut As Single()
        Private _chScratch As Single()

        ' ---- take-saving events (raised from the save worker thread) -----------------
        Public Event LoopSaved(ByVal ch As Integer, ByVal fileName As String, ByVal sizeBytes As Long)
        Public Event LoopSaveFailed(ByVal ch As Integer, ByVal reason As String)
        Public Event MasterSaved(ByVal fileName As String, ByVal sizeBytes As Long)

        ' ------------------------------------------------------------------------------

        Public Sub New()
            _inCb = New Winmm.WaveInProc(AddressOf OnWaveInProc)
            _outCb = New Winmm.WaveOutProc(AddressOf OnWaveOutProc)
            _scratchIn = New Single(_blockSamples - 1) {}
            _scratchOut = New Single(_blockSamples - 1) {}
            _chScratch = New Single(_blockSamples - 1) {}
        End Sub

        Public ReadOnly Property HasInput As Boolean
            Get
                Return _hasInput
            End Get
        End Property

        Public ReadOnly Property OutPeak As Single
            Get
                Return _outPeak
            End Get
        End Property

        Private Function InRange(ByVal ch As Integer) As Boolean
            Return ch >= 0 AndAlso ch < ChannelCount
        End Function

        Private Function InputBytesPerSample() As Integer
            Return _inputChannels * 2
        End Function

        ' ============================================================================
        '  Device lifecycle
        ' ============================================================================

        ''' <summary>Opens playback (required) and capture (if present). Returns an
        ''' error message, or Nothing on success.</summary>
        Public Function Open() As String
            Dim wf As Winmm.WAVEFORMATEX
            wf.wFormatTag = Winmm.WAVE_FORMAT_PCM
            wf.nChannels = 1
            wf.nSamplesPerSec = SampleRate
            wf.wBitsPerSample = 16
            wf.nBlockAlign = 2
            wf.nAvgBytesPerSec = SampleRate * 2
            wf.cbSize = 0

            If Winmm.waveOutGetNumDevs() < 1 Then
                Return "No audio output device found."
            End If

            Dim err As Integer = Winmm.waveOutOpen(_waveOutH, Winmm.WAVE_MAPPER, wf,
                                                   Marshal.GetFunctionPointerForDelegate(_outCb),
                                                   IntPtr.Zero, Winmm.CALLBACK_FUNCTION)
            If err <> Winmm.MMSYSERR_NOERROR Then
                Return "Cannot open output device: " & Winmm.DescribeMmsysErr(err)
            End If

            _outSlots = New PlaySlot(PlayBuffers - 1) {}
            For i As Integer = 0 To PlayBuffers - 1
                Dim s As New PlaySlot()
                s.DataPtr = Marshal.AllocHGlobal(_blockBytes)
                s.HdrPtr = Marshal.AllocHGlobal(_hdrSize)
                ZeroMem(s.DataPtr, _blockBytes)
                WriteHeader(s, _blockBytes)
                Winmm.waveOutPrepareHeader(_waveOutH, s.HdrPtr, _hdrSize)
                Winmm.waveOutWrite(_waveOutH, s.HdrPtr, _hdrSize)
                _outSlots(i) = s
            Next

            _hasInput = Winmm.waveInGetNumDevs() > 0
            If _hasInput Then
                Dim nDev As Integer = Winmm.waveInGetNumDevs()
                _inputNames = New String(nDev - 1) {}
                For d As Integer = 0 To nDev - 1
                    Dim caps As Winmm.WAVEINCAPS
                    If Winmm.waveInGetDevCaps(d, caps, Marshal.SizeOf(GetType(Winmm.WAVEINCAPS))) = 0 Then
                        _inputNames(d) = Winmm.CapsDeviceName(caps)
                    Else
                        _inputNames(d) = "Device " & d.ToString()
                    End If
                Next
                ' open the first device explicitly so the chooser has a real target
                Dim target As Integer = 0
                Dim ferr As Integer = OpenWaveInDevice(target, 1)
                If ferr <> Winmm.MMSYSERR_NOERROR Then
                    ferr = OpenWaveInDevice(target, 2)
                End If
                If ferr = Winmm.MMSYSERR_NOERROR Then
                    _currentInput = target
                    _hasInput = True
                Else
                    ferr = Winmm.waveInOpen(_waveInH, Winmm.WAVE_MAPPER, MakeInFormat(1),
                                            Marshal.GetFunctionPointerForDelegate(_inCb),
                                            IntPtr.Zero, Winmm.CALLBACK_FUNCTION)
                    If ferr <> Winmm.MMSYSERR_NOERROR Then
                        _hasInput = False
                    Else
                        _inputChannels = 1
                        _currentInput = -1
                    End If
                End If
                If _hasInput Then
                    _inSlots = New CaptureSlot(CaptureBuffers - 1) {}
                    For i As Integer = 0 To CaptureBuffers - 1
                        Dim s As New CaptureSlot()
                        s.DataPtr = Marshal.AllocHGlobal(_blockBytes * _inputChannels)
                        s.HdrPtr = Marshal.AllocHGlobal(_hdrSize)
                        ZeroMem(s.DataPtr, _blockBytes * _inputChannels)
                        WriteHeader(s, _blockBytes * _inputChannels)
                        Winmm.waveInPrepareHeader(_waveInH, s.HdrPtr, _hdrSize)
                        Winmm.waveInAddBuffer(_waveInH, s.HdrPtr, _hdrSize)
                        _inSlots(i) = s
                    Next
                    Winmm.waveInStart(_waveInH)
                End If
            End If
            Return Nothing
        End Function

        Private Function MakeInFormat(ByVal channels As Integer) As Winmm.WAVEFORMATEX
            Dim wf As Winmm.WAVEFORMATEX
            wf.wFormatTag = Winmm.WAVE_FORMAT_PCM
            wf.nChannels = CShort(channels)
            wf.nSamplesPerSec = SampleRate
            wf.wBitsPerSample = 16
            wf.nBlockAlign = CShort(channels * 2)
            wf.nAvgBytesPerSec = SampleRate * channels * 2
            wf.cbSize = 0
            Return wf
        End Function

        ''' <summary>Opens the capture device with the requested channel count
        ''' and allocates its slots. Returns the winmm error code.</summary>
        Private Function OpenWaveInDevice(ByVal devId As Integer, ByVal channels As Integer) As Integer
            Dim wf As Winmm.WAVEFORMATEX = MakeInFormat(channels)
            Dim err As Integer = Winmm.waveInOpen(_waveInH, devId, wf,
                                                  Marshal.GetFunctionPointerForDelegate(_inCb),
                                                  IntPtr.Zero, Winmm.CALLBACK_FUNCTION)
            If err = Winmm.MMSYSERR_NOERROR Then
                _inputChannels = channels
            End If
            Return err
        End Function

        ' ---- input device selection --------------------------------------------------

        Public ReadOnly Property InputDeviceCount As Integer
            Get
                Return _inputNames.Length
            End Get
        End Property

        Public Function InputDeviceName(ByVal i As Integer) As String
            If i < 0 OrElse i >= _inputNames.Length Then Return ""
            Return _inputNames(i)
        End Function

        Public ReadOnly Property CurrentInputDevice As Integer
            Get
                Return _currentInput
            End Get
        End Property

        ''' <summary>Switches the live capture to another input device
        ''' (Stereo Mix, second mic, ...) without touching playback.</summary>
        Public Sub SetInputDevice(ByVal i As Integer)
                If _inputNames.Length = 0 Then Return
                If i < 0 Then i = 0
                If i >= _inputNames.Length Then i = _inputNames.Length - 1
                If i = _currentInput Then Return

                ' close the old device lock-free: callbacks see the flag and
                ' return without touching memory (no deadlock with waveInReset)
                _inputSwap = True
                If _waveInH <> IntPtr.Zero Then
                    Winmm.waveInStop(_waveInH)
                    Winmm.waveInReset(_waveInH)
                    Winmm.waveInClose(_waveInH)
                    _waveInH = IntPtr.Zero
                End If

                SyncLock _inGate
                    If _inSlots IsNot Nothing Then
                        For Each s As CaptureSlot In _inSlots
                            If s IsNot Nothing Then
                                Winmm.waveInUnprepareHeader(_waveInH, s.HdrPtr, _hdrSize)
                                Marshal.FreeHGlobal(s.HdrPtr)
                                Marshal.FreeHGlobal(s.DataPtr)
                            End If
                        Next
                    End If
                    _inSlots = Nothing

                    ' Stereo Mix and friends are often stereo-only: try mono first,
                    ' fall back to stereo and downmix in the capture callback.
                    Dim ierr As Integer = OpenWaveInDevice(i, 1)
                    If ierr <> Winmm.MMSYSERR_NOERROR Then
                        ierr = OpenWaveInDevice(i, 2)
                    End If
                    If ierr <> Winmm.MMSYSERR_NOERROR Then
                        _hasInput = False
                        _currentInput = -1
                        _inputSwap = False
                        Return
                    End If
                    _hasInput = True
                    _currentInput = i
                    _inSlots = New CaptureSlot(CaptureBuffers - 1) {}
                    For k As Integer = 0 To CaptureBuffers - 1
                        Dim s As New CaptureSlot()
                        s.DataPtr = Marshal.AllocHGlobal(_blockBytes * _inputChannels)
                        s.HdrPtr = Marshal.AllocHGlobal(_hdrSize)
                        ZeroMem(s.DataPtr, _blockBytes * _inputChannels)
                        WriteHeader(s, _blockBytes * _inputChannels)
                        Winmm.waveInPrepareHeader(_waveInH, s.HdrPtr, _hdrSize)
                        Winmm.waveInAddBuffer(_waveInH, s.HdrPtr, _hdrSize)
                        _inSlots(k) = s
                    Next
                    Winmm.waveInStart(_waveInH)
                    _inputSwap = False
                End SyncLock
            End Sub

        Public Sub Close()
            SyncLock _gate
                _closing = True
            End SyncLock

            If _waveOutH <> IntPtr.Zero Then
                Winmm.waveOutReset(_waveOutH)
                SyncLock _gate
                    If _outSlots IsNot Nothing Then
                        For Each s As PlaySlot In _outSlots
                            If s IsNot Nothing Then
                                Winmm.waveOutUnprepareHeader(_waveOutH, s.HdrPtr, _hdrSize)
                                Marshal.FreeHGlobal(s.HdrPtr)
                                Marshal.FreeHGlobal(s.DataPtr)
                            End If
                        Next
                    End If
                End SyncLock
                Winmm.waveOutClose(_waveOutH)
                _waveOutH = IntPtr.Zero
            End If

            If _waveInH <> IntPtr.Zero Then
                Winmm.waveInStop(_waveInH)
                Winmm.waveInReset(_waveInH)
                SyncLock _inGate
                    If _inSlots IsNot Nothing Then
                        For Each s As CaptureSlot In _inSlots
                            If s IsNot Nothing Then
                                Winmm.waveInUnprepareHeader(_waveInH, s.HdrPtr, _hdrSize)
                                Marshal.FreeHGlobal(s.HdrPtr)
                                Marshal.FreeHGlobal(s.DataPtr)
                            End If
                        Next
                    End If
                End SyncLock
                Winmm.waveInClose(_waveInH)
                _waveInH = IntPtr.Zero
            End If
        End Sub' ============================================================================
        '  Public control API  (called from the UI thread)
        ' ============================================================================

        ''' <summary>Press RECORD on a channel: starts the 1 s count-in, then
        ''' captures up to 5 s. Pressing again while armed cancels; while
        ''' recording it stops and stores the take.</summary>
        Public Sub BeginRecording(ByVal ch As Integer)
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                Select Case c.State
                    Case LooperState.Armed
                        ' cancel the count-in
                        c.State = If(HasLoopLocked(c), LooperState.Stopped, LooperState.Idle)
                    Case LooperState.Recording
                        FinalizeRecording(ch, True)
                    Case Else
                        c.State = LooperState.Armed
                        c.ArmStartTick = Environment.TickCount
                        ThreadPool.QueueUserWorkItem(Sub() StartAfterCountIn(ch))
                End Select
            End SyncLock
        End Sub

        Private Sub StartAfterCountIn(ByVal ch As Integer)
            Dim wait As Integer = 1000
            SyncLock _gate
                If InRange(ch) AndAlso _chans(ch).State = LooperState.Armed Then
                    wait = Math.Max(0, 1000 - (Environment.TickCount - _chans(ch).ArmStartTick))
                End If
            End SyncLock
            Thread.Sleep(wait)
            SyncLock _gate
                If InRange(ch) AndAlso _chans(ch).State = LooperState.Armed Then
                    BeginRecordingCore(ch)
                End If
            End SyncLock
        End Sub

        Public Sub EndRecording(ByVal ch As Integer)
            SyncLock _gate
                If InRange(ch) AndAlso _chans(ch).State = LooperState.Recording Then
                    FinalizeRecording(ch, True)
                End If
            End SyncLock
        End Sub

        ''' <summary>Press STOP on a channel: ends a running recording and
        ''' stores the take (record > stop > play), or halts that channel's
        ''' playback. Idle/stopped are no-ops.</summary>
        Public Sub StopLoop(ByVal ch As Integer)
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                Select Case c.State
                    Case LooperState.Armed
                        c.State = If(HasLoopLocked(c), LooperState.Stopped, LooperState.Idle)
                    Case LooperState.Recording
                        FinalizeRecording(ch, True)
                    Case LooperState.Playing
                        c.State = LooperState.Stopped
                End Select
            End SyncLock
        End Sub

        ''' <summary>ESC: stops all channels (recordings become stored takes).</summary>
        Public Sub StopAll()
            SyncLock _gate
                For ch As Integer = 0 To ChannelCount - 1
                    Dim c As ChannelState = _chans(ch)
                    Select Case c.State
                        Case LooperState.Armed
                            c.State = If(HasLoopLocked(c), LooperState.Stopped, LooperState.Idle)
                        Case LooperState.Recording
                            FinalizeRecording(ch, True)
                        Case LooperState.Playing
                            c.State = LooperState.Stopped
                    End Select
                Next
            End SyncLock
        End Sub

        ''' <summary>Press PLAY on a channel: starts looping its stored take
        ''' from the top (press again to pause).</summary>
        Public Sub Play(ByVal ch As Integer)
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                If Not HasLoopLocked(c) Then Return
                Select Case c.State
                    Case LooperState.Stopped
                        RebuildGenerator(ch)
                        c.Generator.Reset()
                        c.State = LooperState.Playing
                    Case LooperState.Playing
                        c.State = LooperState.Stopped
                End Select
            End SyncLock
        End Sub

        ''' <summary>Loop window: startFrac/endFrac are fractions (0..1) of the
        ''' recorded take that mark where the loop starts and ends. A minimum
        ''' loop length is enforced.</summary>
        Public Sub SetLoopWindow(ByVal ch As Integer, ByVal startFrac As Single,
                                 ByVal endFrac As Single)
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                Dim lo As Single = Math.Max(0.0F, Math.Min(1.0F, startFrac))
                Dim hi As Single = Math.Max(0.0F, Math.Min(1.0F, endFrac))
                If c.LoopFullLen > 0 Then
                    Dim minLen As Single = CSng(Math.Max(256, _crossfadeSamples * 2)) / CSng(c.LoopFullLen)
                    If hi - lo < minLen Then
                        If hi < minLen Then
                            hi = minLen
                        ElseIf lo > 1.0F - minLen Then
                            lo = 1.0F - minLen
                        Else
                            ' keep end, push start left
                            lo = hi - minLen
                        End If
                    End If
                End If
                c.LoopStartFrac = lo
                c.LoopEndFrac = hi
                If c.State = LooperState.Playing Then RebuildGenerator(ch)
            End SyncLock
        End Sub

        Public Function LoopStartFracOf(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).LoopStartFrac
                Return 0.0F
            End SyncLock
        End Function

        Public Function LoopEndFracOf(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).LoopEndFrac
                Return 1.0F
            End SyncLock
        End Function

        ''' <summary>Repeat speed: 0.25 super slow .. 4 very fast (default 1).</summary>
        Public Sub SetRepeatSpeed(ByVal ch As Integer, ByVal speed As Single)
            SyncLock _gate
                If Not InRange(ch) Then Return
                _chans(ch).RepeatSpeed = Math.Max(0.25F, Math.Min(4.0F, speed))
                If _chans(ch).State = LooperState.Playing Then ApplyRate(_chans(ch))
            End SyncLock
        End Sub

        Public Function RepeatSpeedOf(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).RepeatSpeed
                Return 1.0F
            End SyncLock
        End Function

        ''' <summary>Channel volume in dB, -12 (quiet) .. 0 (unity).</summary>
        Public Sub SetChannelVolume(ByVal ch As Integer, ByVal db As Single)
            SyncLock _gate
                If Not InRange(ch) Then Return
                _chans(ch).VolumeDb = Math.Max(-12.0F, Math.Min(0.0F, db))
            End SyncLock
        End Sub

        Public Function ChannelVolumeDbOf(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).VolumeDb
                Return 0.0F
            End SyncLock
        End Function

        Public Sub SetMasterVolume(ByVal db As Single)
            SyncLock _gate
                _masterVolumeDb = Math.Max(-12.0F, Math.Min(0.0F, db))
            End SyncLock
        End Sub

        ''' <summary>Starts recording the final master mix (up to 60 s).</summary>
        Public Sub BeginMasterRecord()
            SyncLock _gate
                _masterRecFill = 0
                _masterRecording = True
            End SyncLock
        End Sub

        Public Sub EndMasterRecord()
            SyncLock _gate
                If Not _masterRecording Then Return
                _masterRecording = False
                If _masterRecFill >= 256 Then
                    SaveMasterAsync()
                End If
            End SyncLock
        End Sub

        Public Function MasterRecording() As Boolean
            SyncLock _gate
                Return _masterRecording
            End SyncLock
        End Function

        Public Function MasterRecordSeconds() As Single
            SyncLock _gate
                Return CSng(_masterRecFill) / CSng(SampleRate)
            End SyncLock
        End Function

        ''' <summary>Factory reset: stops everything, erases every loop and
        ''' returns all channels and the master to their defaults. Saved
        ''' MP3s on disk are left alone.</summary>
        Public Sub ResetAll()
            SyncLock _gate
                For ch As Integer = 0 To ChannelCount - 1
                    Dim c As ChannelState = _chans(ch)
                    c.State = LooperState.Idle
                    c.RecScratch = Nothing
                    c.RecFill = 0
                    c.LoopRef = Nothing
                    c.LoopFullLen = 0
                    c.LoopStartFrac = 0.0F
                    c.LoopEndFrac = 1.0F
                    c.RepeatSpeed = 1.0F
                    c.PitchSemis = 0
                    c.DistortOn = False
                    c.DistortAmount = 1.0F
                    c.HellOn = False
                    c.ReverbOn = False
                    c.DenoisOn = False
                    c.Denoiser.Reset()
                    c.DelayOn = False
                    c.DelayDiv = 4
                    c.DelayPingPong = False
                    c.Delay.Reset()
                    c.FlangeOn = False
                    c.TremOn = False
                    c.CrushOn = False
                    c.FlangePhase = 0.0
                    c.FlangePos = 0
                    Array.Clear(c.FlangeBuf, 0, c.FlangeBuf.Length)
                    c.TremPhase = 0.0
                    c.CrushHold = 0.0F
                    c.CrushCount = 0
                    c.QuantDown = False
                    c.QuantUp = False
                    c.QuantFull = False
                    c.QuantTimer = 0.0
                    c.VolumeDb = 0.0F
                    c.SidechainSource = -1
                    c.SidechainGain = 1.0F
                    c.Generator.Configure(Nothing, 0, 1, _crossfadeSamples, 0)
                    c.Generator.SetRepeat(1.0)
                    c.LastSavedFile = ""
                    _monitor(ch).Clear()
                Next
                _masterDistort = False
                _masterHell = False
                _masterLow12 = False
                _masterLow24 = False
                _masterHigh12 = False
                _masterHigh24 = False
                SetMasterCut(1000.0F)
                _masterLp12.Reset()
                _masterLp24.Reset()
                _masterHp12.Reset()
                _masterHp24.Reset()
                _masterVolumeDb = 0.0F
                _masterRecording = False
                _masterRecFill = 0
                _eqLow.SetGainDb(0.0F)
                _eqMid.SetGainDb(0.0F)
                _eqHigh.SetGainDb(0.0F)
            End SyncLock
        End Sub

        Public Function MasterVolumeDb() As Single
            SyncLock _gate
                Return _masterVolumeDb
            End SyncLock
        End Function

        Public Sub SetPitch(ByVal ch As Integer, ByVal semis As Integer)
            SyncLock _gate
                If Not InRange(ch) Then Return
                _chans(ch).PitchSemis = semis
                If _chans(ch).State = LooperState.Playing Then ApplyRate(_chans(ch))
            End SyncLock
        End Sub

        Public Sub SetDistortion(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If InRange(ch) Then _chans(ch).DistortOn = enabled
            End SyncLock
        End Sub

        Public Sub SetDistortionAmount(ByVal ch As Integer, ByVal amount As Single)
            SyncLock _gate
                If InRange(ch) Then
                    _chans(ch).DistortAmount = Math.Max(0.0F, Math.Min(1.0F, amount))
                End If
            End SyncLock
        End Sub

        ''' <summary>Quantum pitch randomizer: while enabled, the channel's
        ''' playback pitch re-randomizes every 0.25 s. Down = -24..0, Up =
        ''' 0..+24, Full = -24..+24 (added on top of the pitch wheel,
        ''' clamped to +/-24).</summary>
        Public Sub SetQuant(ByVal ch As Integer, ByVal full As Boolean, ByVal down As Boolean,
                            ByVal up As Boolean)
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                c.QuantFull = full
                c.QuantDown = down
                c.QuantUp = up
                If Not (full OrElse down OrElse up) Then
                    ' restore the wheel pitch cleanly
                    ApplyRate(c)
                End If
                c.QuantTimer = 0.0
            End SyncLock
        End Sub

        Public Function QuantFullOn(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).QuantFull
                Return False
            End SyncLock
        End Function

        Public Function QuantDownOn(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).QuantDown
                Return False
            End SyncLock
        End Function

        Public Function QuantUpOn(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).QuantUp
                Return False
            End SyncLock
        End Function

        ''' <summary>Testable roll logic: draws one random semitone offset from
        ''' the enabled ranges (mixed modes pick one range per roll).</summary>
        Friend Shared Function RollQuantOffset(ByVal down As Boolean, ByVal up As Boolean,
                                               ByVal full As Boolean) As Integer
            Dim ranges As New System.Collections.Generic.List(Of Integer())()
            If full Then ranges.Add(New Integer() {-24, 24})
            If down Then ranges.Add(New Integer() {-24, 0})
            If up Then ranges.Add(New Integer() {0, 24})
            If ranges.Count = 0 Then Return 0
            SyncLock _quantRndLock
                Dim pick As Integer() = ranges(_quantRnd.Next(0, ranges.Count))
                Return _quantRnd.Next(pick(0), pick(1) + 1)
            End SyncLock
        End Function

        Private Shared ReadOnly _quantRnd As New Random(20260821)
        Private Shared ReadOnly _quantRndLock As New Object()

        Private Shared Function ClampSemis(ByVal v As Integer) As Integer
            If v < -24 Then Return -24
            If v > 24 Then Return 24
            Return v
        End Function

        ''' <summary>Sidechain: srcCh is the channel whose hits duck this
        ''' channel's volume. srcCh = -1 disables; selecting yourself is a no-op.</summary>
        Public Sub SetSidechain(ByVal ch As Integer, ByVal srcCh As Integer)
            SyncLock _gate
                If Not InRange(ch) Then Return
                If srcCh = ch OrElse srcCh < -1 OrElse srcCh >= ChannelCount Then srcCh = -1
                Dim c As ChannelState = _chans(ch)
                c.SidechainSource = srcCh
                c.SidechainGain = 1.0F
            End SyncLock
        End Sub

        Public Function SidechainOf(ByVal ch As Integer) As Integer
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).SidechainSource
                Return -1
            End SyncLock
        End Function

        ''' <summary>Duck target gain from the source channel's peak level:
        ''' full duck (down to 0.3) when the source hits about -12 dBFS.</summary>
        Public Shared Function DuckTarget(ByVal sourcePeak As Single) As Single
            Dim duck As Single = Math.Min(1.0F, sourcePeak / 0.25F)
            If duck < 0.0F Then duck = 0.0F
            Return 1.0F - 0.7F * duck
        End Function

        Public Sub SetMasterDistortion(ByVal enabled As Boolean)
            SyncLock _gate
                _masterDistort = enabled
            End SyncLock
        End Sub

        Public Sub SetMasterLow12(ByVal enabled As Boolean)
            SyncLock _gate
                _masterLow12 = enabled
                If enabled Then _masterLp12.Reset()
            End SyncLock
        End Sub

        Public Sub SetMasterLow24(ByVal enabled As Boolean)
            SyncLock _gate
                _masterLow24 = enabled
                If enabled Then _masterLp24.Reset()
            End SyncLock
        End Sub

        Public Function ChannelPeak(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) Then Return _lastPeak(ch)
                Return 0.0F
            End SyncLock
        End Function

        ' ---- read state ----------------------------------------------------------

        Public Function GetState(ByVal ch As Integer) As LooperState
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).State
                Return LooperState.Idle
            End SyncLock
        End Function

        Public Function HasLoop(ByVal ch As Integer) As Boolean
            SyncLock _gate
                Return InRange(ch) AndAlso HasLoopLocked(_chans(ch))
            End SyncLock
        End Function

        Public Function LoopSeconds(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) AndAlso _chans(ch).LoopFullLen > 0 Then
                    Dim c As ChannelState = _chans(ch)
                    Dim n As Integer = CInt(Math.Floor(CDbl(c.LoopEndFrac - c.LoopStartFrac) *
                                                       CDbl(c.LoopFullLen)))
                    If n < 1 Then n = 1
                    Return CSng(n) / CSng(SampleRate)
                End If
                Return 0.0F
            End SyncLock
        End Function

        Public Function PitchOf(ByVal ch As Integer) As Integer
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).PitchSemis
                Return 0
            End SyncLock
        End Function

        Public Function DistortOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).DistortOn
                Return False
            End SyncLock
        End Function

        Public Function DistortAmountOf(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).DistortAmount
                Return 1.0F
            End SyncLock
        End Function

        Public Sub SetHell(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If InRange(ch) Then _chans(ch).HellOn = enabled
            End SyncLock
        End Sub

        Public Function HellOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).HellOn
                Return False
            End SyncLock
        End Function

        Public Sub SetMasterHell(ByVal enabled As Boolean)
            SyncLock _gate
                _masterHell = enabled
            End SyncLock
        End Sub

        Public Function MasterHell() As Boolean
            SyncLock _gate
                Return _masterHell
            End SyncLock
        End Function

        Public Sub SetMasterHigh12(ByVal enabled As Boolean)
            SyncLock _gate
                _masterHigh12 = enabled
                If enabled Then _masterHp12.Reset()
            End SyncLock
        End Sub

        Public Function MasterHigh12() As Boolean
            SyncLock _gate
                Return _masterHigh12
            End SyncLock
        End Function

        Public Sub SetMasterHigh24(ByVal enabled As Boolean)
            SyncLock _gate
                _masterHigh24 = enabled
                If enabled Then _masterHp24.Reset()
            End SyncLock
        End Sub

        Public Function MasterHigh24() As Boolean
            SyncLock _gate
                Return _masterHigh24
            End SyncLock
        End Function

        ''' <summary>Filter cut in Hz (200..8000); retunes LOW12/LOW24 and
        ''' HIGH12/HIGH24 together.</summary>
        Public Sub SetMasterCut(ByVal hz As Single)
            SyncLock _gate
                If hz < 200.0F Then hz = 200.0F
                If hz > 8000.0F Then hz = 8000.0F
                _masterCutHz = hz
                _masterLp12.SetFreq(hz)
                _masterLp24.SetFreq(hz)
                _masterHp12.SetFreq(hz)
                _masterHp24.SetFreq(hz)
            End SyncLock
        End Sub

        Public Function MasterCutHz() As Single
            SyncLock _gate
                Return CSng(_masterCutHz)
            End SyncLock
        End Function

        Public Sub SetReverb(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If InRange(ch) Then _chans(ch).ReverbOn = enabled
            End SyncLock
        End Sub

        Public Function ReverbOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).ReverbOn
                Return False
            End SyncLock
        End Function

        Public Sub SetDenois(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If InRange(ch) Then
                    Dim c As ChannelState = _chans(ch)
                    c.DenoisOn = enabled
                    If enabled Then c.Denoiser.Reset()
                End If
            End SyncLock
        End Sub

        Public Function DenoisOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).DenoisOn
                Return False
            End SyncLock
        End Function

        Public Sub SetDelayOn(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                c.DelayOn = enabled
                If enabled Then c.Delay.Reset()
            End SyncLock
        End Sub

        Public Sub SetDelayMode(ByVal ch As Integer, ByVal div As Integer, ByVal pingPong As Boolean)
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                If div < 2 Then div = 2
                If div > 32 Then div = 32
                c.DelayDiv = div
                c.DelayPingPong = pingPong
            End SyncLock
        End Sub

        Public Function DelayOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).DelayOn
                Return False
            End SyncLock
        End Function

        Public Function DelayDivOf(ByVal ch As Integer) As Integer
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).DelayDiv
                Return 4
            End SyncLock
        End Function

        Public Function DelayPingPongOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).DelayPingPong
                Return False
            End SyncLock
        End Function

        Public Sub SetFlange(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If InRange(ch) Then
                    Dim c As ChannelState = _chans(ch)
                    c.FlangeOn = enabled
                    c.FlangePhase = 0.0
                    Array.Clear(c.FlangeBuf, 0, c.FlangeBuf.Length)
                    c.FlangePos = 0
                End If
            End SyncLock
        End Sub

        Public Function FlangeOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).FlangeOn
                Return False
            End SyncLock
        End Function

        Public Sub SetTremolo(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If InRange(ch) Then
                    _chans(ch).TremOn = enabled
                    _chans(ch).TremPhase = 0.0
                End If
            End SyncLock
        End Sub

        Public Function TremoloOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).TremOn
                Return False
            End SyncLock
        End Function

        Public Sub SetCrush(ByVal ch As Integer, ByVal enabled As Boolean)
            SyncLock _gate
                If InRange(ch) Then
                    Dim c As ChannelState = _chans(ch)
                    c.CrushOn = enabled
                    c.CrushCount = 0
                    c.CrushHold = 0.0F
                End If
            End SyncLock
        End Sub

        Public Function CrushOnOf(ByVal ch As Integer) As Boolean
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).CrushOn
                Return False
            End SyncLock
        End Function

        ''' <summary>Master 3-band EQ gains in dB (-12..+12),
        ''' lows 200 Hz shelf, mids 1 kHz bell, highs 4 kHz shelf.</summary>
        Public Sub SetMasterEq(ByVal lowDb As Single, ByVal midDb As Single, ByVal highDb As Single)
            SyncLock _gate
                _eqLow.SetGainDb(lowDb)
                _eqMid.SetGainDb(midDb)
                _eqHigh.SetGainDb(highDb)
            End SyncLock
        End Sub

        Public Function MasterEqLow() As Single
            SyncLock _gate : Return _eqLow.GainDb : End SyncLock
        End Function

        Public Function MasterEqMid() As Single
            SyncLock _gate : Return _eqMid.GainDb : End SyncLock
        End Function

        Public Function MasterEqHigh() As Single
            SyncLock _gate : Return _eqHigh.GainDb : End SyncLock
        End Function

        Public Function MasterDistort() As Boolean
            SyncLock _gate : Return _masterDistort : End SyncLock
        End Function

        Public Function MasterLow12() As Boolean
            SyncLock _gate : Return _masterLow12 : End SyncLock
        End Function

        Public Function MasterLow24() As Boolean
            SyncLock _gate : Return _masterLow24 : End SyncLock
        End Function

        Public Function RecordedSeconds(ByVal ch As Integer) As Single
            SyncLock _gate
                If InRange(ch) Then
                    If _chans(ch).State = LooperState.Recording Then
                        Return CSng(_chans(ch).RecFill) / CSng(SampleRate)
                    End If
                    Return CSng(_chans(ch).LoopFullLen) / CSng(SampleRate)
                End If
                Return 0.0F
            End SyncLock
        End Function

        Public Function ArmedRemainingMs(ByVal ch As Integer) As Integer
            SyncLock _gate
                If InRange(ch) AndAlso _chans(ch).State = LooperState.Armed Then
                    Return Math.Max(0, 1000 - (Environment.TickCount - _chans(ch).ArmStartTick))
                End If
                Return 0
            End SyncLock
        End Function

        Public Function LastSavedName(ByVal ch As Integer) As String
            SyncLock _gate
                If InRange(ch) Then Return _chans(ch).LastSavedFile
                Return ""
            End SyncLock
        End Function

        ' ============================================================================
        '  Internal state transitions (must be called with _gate held)
        ' ============================================================================

        Private Function HasLoopLocked(ByVal c As ChannelState) As Boolean
            Return c.LoopRef IsNot Nothing AndAlso c.LoopFullLen >= 256
        End Function

        Private Sub BeginRecordingCore(ByVal ch As Integer)
            Dim c As ChannelState = _chans(ch)
            c.RecScratch = New Single(_maxSamples - 1) {}
            c.RecFill = 0
            c.State = LooperState.Recording
            c.RecStartTick = Environment.TickCount
            _monitor(ch).Clear()
        End Sub

        Private Sub FinalizeRecording(ByVal ch As Integer, ByVal trimTail As Boolean)
            Dim c As ChannelState = _chans(ch)
            Dim n As Integer = c.RecFill
            If trimTail Then
                ' the click of the STOP press just landed: erase the last
                ' quarter second so it never ends up in the take
                Dim trimSamples As Integer = CInt(StopTrimSeconds * CSng(SampleRate))
                n = Math.Max(0, n - trimSamples)
            End If
            If n < 256 Then
                ' Too short to be useful: drop it.
                c.State = LooperState.Idle
                c.LoopRef = Nothing
                c.LoopFullLen = 0
                c.Generator.Configure(Nothing, 0, 1, _crossfadeSamples, c.PitchSemis)
                Return
            End If
            Dim arr As Single() = New Single(n - 1) {}
            Array.Copy(c.RecScratch, arr, n)
            Normalize(arr)
            c.LoopRef = arr
            c.LoopFullLen = n
            c.State = LooperState.Stopped
            RebuildGenerator(ch)
            SaveLoopAsync(ch)
        End Sub

        Private Sub RebuildGenerator(ByVal ch As Integer)
            Dim c As ChannelState = _chans(ch)
            If c.LoopRef Is Nothing OrElse c.LoopFullLen < 2 Then
                c.Generator.Configure(Nothing, 0, 1, _crossfadeSamples, c.PitchSemis)
                Return
            End If
            Dim start As Integer = CInt(Math.Floor(CDbl(c.LoopStartFrac) * CDbl(c.LoopFullLen)))
            Dim len As Integer = CInt(Math.Floor(CDbl(c.LoopEndFrac - c.LoopStartFrac) * CDbl(c.LoopFullLen)))
            If len < 256 Then len = 256
            c.Generator.Configure(c.LoopRef, start, len, _crossfadeSamples, c.PitchSemis)
            c.Generator.SetRepeat(CDbl(c.RepeatSpeed))
        End Sub

        ''' <summary>Push the channel's effective rate (wheel pitch + repeat
        ''' speed) into its generator.</summary>
        Private Sub ApplyRate(ByVal c As ChannelState)
            c.Generator.SetPitch(c.PitchSemis)
            c.Generator.SetRepeat(CDbl(c.RepeatSpeed))
        End Sub

        Private Shared Sub Normalize(ByVal arr As Single())
            ' Remove DC offset, then scale to a safe peak so the loop never
            ' distorts and plays at a consistent level.
            Dim sum As Double = 0.0
            For i As Integer = 0 To arr.Length - 1
                sum += arr(i)
            Next
            Dim mean As Single = CSng(sum / CDbl(arr.Length))
            Dim peak As Single = 0.0F
            For i As Integer = 0 To arr.Length - 1
                Dim v As Single = arr(i) - mean
                arr(i) = v
                Dim a As Single = Math.Abs(v)
                If a > peak Then peak = a
            Next
            If peak > 0.000001F Then
                Dim gain As Single = 0.9F / peak
                If gain < 1.0F Then
                    For i As Integer = 0 To arr.Length - 1
                        arr(i) = arr(i) * gain
                    Next
                End If
            End If
        End Sub

        ' ============================================================================
        '  Take saving  (worker thread; audio keeps playing)
        ' ============================================================================

        Private Sub SaveLoopAsync(ByVal ch As Integer)
            Dim c As ChannelState = _chans(ch)
            Dim copy As Single() = Nothing
            Dim len As Integer = 0
            SyncLock _gate
                If c.LoopRef Is Nothing OrElse c.LoopFullLen < 256 Then Return
                copy = New Single(c.LoopFullLen - 1) {}
                Array.Copy(c.LoopRef, copy, c.LoopFullLen)
                len = c.LoopFullLen
            End SyncLock

            Dim prefix As String = "ch" & (ch + 1).ToString() & "."
            ThreadPool.QueueUserWorkItem(Sub()
                                             Dim dirPath As String =
                                                 Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Loops")
                                             Dim numbered As Integer
                                             SyncLock _saveGate
                                                 Directory.CreateDirectory(dirPath)
                                                 numbered = NextTakeNumber(dirPath, prefix)
                                             End SyncLock
                                             Dim mp3Path As String =
                                                 Path.Combine(dirPath, prefix & numbered.ToString() & ".mp3")
                                             Dim wavPath As String =
                                                 Path.Combine(dirPath, prefix & numbered.ToString() & ".wav")
                                             Try
                                                 AudioFiles.WriteWav(wavPath, copy, len)
                                                 Dim lamePath As String =
                                                     Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lame.exe")
                                                 If AudioFiles.EncodeMp3(lamePath, wavPath, mp3Path) Then
                                                     File.Delete(wavPath)
                                                     SyncLock _gate
                                                         c.LastSavedFile = Path.GetFileName(mp3Path)
                                                     End SyncLock
                                                     RaiseEvent LoopSaved(ch, mp3Path,
                                                                          New FileInfo(mp3Path).Length)
                                                 Else
                                                     ' LAME missing or failed: keep the WAV so the take is not lost.
                                                     SyncLock _gate
                                                         c.LastSavedFile = Path.GetFileName(wavPath)
                                                     End SyncLock
                                                     RaiseEvent LoopSaved(ch, wavPath,
                                                                          New FileInfo(wavPath).Length)
                                                 End If
                                             Catch ex As Exception
                                                 RaiseEvent LoopSaveFailed(ch, ex.Message)
                                             End Try
                                         End Sub)
        End Sub

        ''' <summary>Next take number = highest existing ch<N>.<k>.(mp3|wav) + 1.</summary>
        Private Shared Function NextTakeNumber(ByVal dirPath As String, ByVal prefix As String) As Integer
            Dim max As Integer = 0
            For Each f As String In Directory.GetFiles(dirPath, prefix & "*.*")
                Dim name As String = Path.GetFileNameWithoutExtension(f)   ' chN.k
                If name.Length <= prefix.Length Then Continue For
                Dim numStr As String = name.Substring(prefix.Length)
                Dim v As Integer = 0
                If Integer.TryParse(numStr, v) AndAlso v > max Then max = v
            Next
            Return max + 1
        End Function

        ''' <summary>Saves the master take to mastersex\masterexpN.mp3.</summary>
        Private Sub SaveMasterAsync()
            Dim copy As Single() = Nothing
            Dim len As Integer = 0
            SyncLock _gate
                If _masterRecFill < 256 Then Return
                copy = New Single(_masterRecFill - 1) {}
                Array.Copy(_masterRecordBuf, copy, _masterRecFill)
                len = _masterRecFill
            End SyncLock

            ThreadPool.QueueUserWorkItem(Sub()
                                             Dim dirPath As String =
                                                 Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mastersex")
                                             Dim numbered As Integer
                                             SyncLock _saveGate
                                                 Directory.CreateDirectory(dirPath)
                                                 numbered = NextTakeNumber(dirPath, "masterexp")
                                             End SyncLock
                                             Dim mp3Path As String =
                                                 Path.Combine(dirPath, "masterexp" & numbered.ToString() & ".mp3")
                                             Dim wavPath As String =
                                                 Path.Combine(dirPath, "masterexp" & numbered.ToString() & ".wav")
                                             Try
                                                 AudioFiles.WriteWav(wavPath, copy, len)
                                                 Dim lamePath As String =
                                                     Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lame.exe")
                                                 If AudioFiles.EncodeMp3(lamePath, wavPath, mp3Path) Then
                                                     File.Delete(wavPath)
                                                     RaiseEvent MasterSaved(mp3Path,
                                                                           New FileInfo(mp3Path).Length)
                                                 Else
                                                     RaiseEvent MasterSaved(wavPath,
                                                                           New FileInfo(wavPath).Length)
                                                 End If
                                             Catch ex As Exception
                                             End Try
                                         End Sub)
        End Sub

        ''' <summary>Test-only hook: installs a loop as if a take had just been
        ''' finalized (stored, not playing), then kicks off the save pipeline.</summary>
        Friend Sub SetLoopForTest(ByVal ch As Integer, ByVal samples As Single())
            SyncLock _gate
                If Not InRange(ch) Then Return
                Dim c As ChannelState = _chans(ch)
                If samples Is Nothing OrElse samples.Length < 256 Then Return
                c.LoopRef = samples
                c.LoopFullLen = samples.Length
                c.State = LooperState.Stopped
                RebuildGenerator(ch)
            End SyncLock
            SaveLoopAsync(ch)
        End Sub' ============================================================================
        '  Signal plumbing (called from winmm callback threads, _gate held)
        ' ============================================================================

        Private Sub OnCaptureData(ByVal block As Single(), ByVal count As Integer)
            SyncLock _gate
                For ch As Integer = 0 To ChannelCount - 1
                Dim c As ChannelState = _chans(ch)
                If c.State = LooperState.Recording Then
                    Dim capacity As Integer = c.RecScratch.Length
                    Dim need As Integer = Math.Min(count, capacity - c.RecFill)
                    If need > 0 Then
                        Array.Copy(block, 0, c.RecScratch, c.RecFill, need)
                        c.RecFill += need
                    End If
                    _monitor(ch).Push(block, count)
                    If c.RecFill >= capacity Then
                        FinalizeRecording(ch, False)   ' automatic 5 s stop
                    End If
                End If
                Next
                End SyncLock
        End Sub

        Private Sub OnNeedBlock(ByVal block As Single(), ByVal count As Integer)
            Array.Clear(block, 0, count)
            For ch As Integer = 0 To ChannelCount - 1
                Dim c As ChannelState = _chans(ch)
                Select Case c.State
                    Case LooperState.Recording
                        _monitor(ch).Pop(_chScratch, count)
                    Case LooperState.Playing
                        c.Generator.Read(_chScratch, count)
                    Case Else
                        Array.Clear(_chScratch, 0, count)
                End Select

                ' channel effect chain: denois first, then the rest
                If c.DenoisOn Then
                    c.Denoiser.ProcessBlock(_chScratch, count)
                End If
                If c.DistortOn Then
                    Dim drive As Single = 1.0F + (DistortionDrive - 1.0F) * c.DistortAmount
                    ApplyDistortion(_chScratch, count, drive)
                End If
                If c.HellOn Then
                    ApplyHell(_chScratch, count)
                End If
                If c.ReverbOn Then
                    For i As Integer = 0 To count - 1
                        Dim dry As Single = _chScratch(i)
                        _chScratch(i) = dry * 0.65F + c.Reverb.Process(dry) * 1.2F
                    Next
                End If
                If c.DelayOn Then
                    Dim loopSamps As Integer = CInt(Math.Floor(CDbl(c.LoopEndFrac - c.LoopStartFrac) *
                                                               CDbl(c.LoopFullLen)))
                    Dim div As Integer = If(c.DelayPingPong, 4, c.DelayDiv)
                    Dim base As Integer = loopSamps \ div
                    c.Delay.ProcessBlock(_chScratch, count, base, c.DelayPingPong)
                End If

                If c.FlangeOn Then
                    Dim fDel As Single = 0.0028F * CSng(SampleRate)
                    Dim fDep As Single = 0.0016F * CSng(SampleRate)
                    For i As Integer = 0 To count - 1
                        Dim lfo As Single = CSng(Math.Sin(2.0 * Math.PI * 0.8 * c.FlangePhase))
                        Dim d As Integer = CInt(fDel + fDep * lfo)
                        If d < 1 Then d = 1
                        If d >= c.FlangeBuf.Length Then d = c.FlangeBuf.Length - 1
                        Dim readPos As Integer = c.FlangePos - d
                        If readPos < 0 Then readPos += c.FlangeBuf.Length
                        Dim del As Single = c.FlangeBuf(readPos)
                        Dim x As Single = _chScratch(i)
                        c.FlangeBuf(c.FlangePos) = x * 0.6F + del * 0.4F
                        c.FlangePos = (c.FlangePos + 1) Mod c.FlangeBuf.Length
                        c.FlangePhase += 1.0 / CDbl(SampleRate)
                        If c.FlangePhase > 100000.0 Then c.FlangePhase = 0.0
                        _chScratch(i) = x * 0.65F + del * 0.5F
                    Next
                End If

                If c.TremOn Then
                    For i As Integer = 0 To count - 1
                        Dim g As Single = CSng(1.0 - 0.65 * (0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 5.0 * c.TremPhase)))
                        _chScratch(i) = _chScratch(i) * g
                        c.TremPhase += 1.0 / CDbl(SampleRate)
                        If c.TremPhase > 100000.0 Then c.TremPhase = 0.0
                    Next
                End If

                If c.CrushOn Then
                    For i As Integer = 0 To count - 1
                        c.CrushCount += 1
                        If c.CrushCount >= 64 Then
                            c.CrushCount = 0
                            Dim v As Single = _chScratch(i)
                            c.CrushHold = CSng(Math.Round(CDbl(v) * 31.0)) / 31.0F
                        End If
                        _chScratch(i) = c.CrushHold
                    Next
                End If

                ' quantum pitch randomizer: sample-and-hold every 0.25 s
                If c.State = LooperState.Playing AndAlso
                   (c.QuantDown OrElse c.QuantUp OrElse c.QuantFull) Then
                    c.QuantTimer += count
                    If c.QuantTimer >= CSng(SampleRate) * 0.25 Then
                        c.QuantTimer = 0.0
                        Dim off As Integer = RollQuantOffset(c.QuantDown, c.QuantUp, c.QuantFull)
                        c.Generator.SetPitch(ClampSemis(c.PitchSemis + off))
                        c.Generator.SetRepeat(CDbl(c.RepeatSpeed))
                    End If
                End If

                ' sidechain ducking: the selected source channel's level dips this
                ' channel (smoothed so the gain changes never click)
                If c.SidechainSource >= 0 AndAlso c.SidechainSource < ChannelCount AndAlso
                   c.SidechainSource <> ch Then
                    Dim target As Single = DuckTarget(_lastPeak(c.SidechainSource))
                    Dim alpha As Single = If(target < c.SidechainGain, 0.0023F, 0.00015F)
                    c.SidechainGain += (target - c.SidechainGain) * alpha
                    If c.SidechainGain < 0.0F Then c.SidechainGain = 0.0F
                    Dim g As Single = c.SidechainGain
                    For i As Integer = 0 To count - 1
                        _chScratch(i) = _chScratch(i) * g
                    Next
                End If

                _lastPeak(ch) = MaxAbs(_chScratch, count)

                ' channel volume (-12..0 dB)
                If c.VolumeDb < 0.0F Then
                    Dim g As Single = CSng(Math.Pow(10.0, CDbl(c.VolumeDb) / 20.0))
                    For i As Integer = 0 To count - 1
                        _chScratch(i) = _chScratch(i) * g
                    Next
                End If

                For i As Integer = 0 To count - 1
                    block(i) = block(i) + _chScratch(i)
                Next
            Next

            ' master bus effect chain
            If _masterDistort Then
                ApplyDistortion(block, count, DistortionDrive)
            End If
            If _masterHell Then
                ApplyHell(block, count)
            End If
            If _masterHigh12 Then
                For i As Integer = 0 To count - 1
                    block(i) = _masterHp12.Process(block(i))
                Next
            End If
            If _masterHigh24 Then
                For i As Integer = 0 To count - 1
                    block(i) = _masterHp24.Process(block(i))
                Next
            End If
            If _masterLow12 Then
                For i As Integer = 0 To count - 1
                    block(i) = _masterLp12.Process(block(i))
                Next
            End If
            If _masterLow24 Then
                For i As Integer = 0 To count - 1
                    block(i) = _masterLp24.Process(block(i))
                Next
            End If

            ' master 3-band EQ
            For i As Integer = 0 To count - 1
                Dim v As Single = block(i)
                v = _eqLow.Process(v)
                v = _eqMid.Process(v)
                v = _eqHigh.Process(v)
                block(i) = v
            Next

            ' master volume (-12..0 dB) then output limiter
            If _masterVolumeDb < 0.0F Then
                Dim mg As Single = CSng(Math.Pow(10.0, CDbl(_masterVolumeDb) / 20.0))
                For i As Integer = 0 To count - 1
                    block(i) = block(i) * mg
                Next
            End If
            ApplyLimiter(block, count)

            ' master recorder taps the final mix (auto-stops at 60 s)
            If _masterRecording Then
                For i As Integer = 0 To count - 1
                    If _masterRecFill < _masterRecordBuf.Length Then
                        _masterRecordBuf(_masterRecFill) = block(i)
                        _masterRecFill += 1
                    Else
                        _masterRecording = False
                        SaveMasterAsync()
                        Exit For
                    End If
                Next
            End If

            EnvelopePeak(block, count)
        End Sub

        ''' <summary>Soft-knee output limiter: signals below -12 dB pass
        ''' untouched; anything louder is compressed toward -0.2 dBFS so the
        ''' mix can never clip.</summary>
        Friend Shared Sub ApplyLimiter(ByVal block As Single(), ByVal count As Integer)
            Const ceiling As Single = 0.974F            ' about -0.2 dBFS
            Const knee As Single = 0.251F               ' about -12 dBFS
            Dim span As Single = 1.0F - knee
            For i As Integer = 0 To count - 1
                Dim a As Single = block(i)
                Dim mag As Single = Math.Abs(a)
                If mag > knee Then
                    Dim overshoot As Single = (mag - knee) / span
                    Dim reduced As Single = knee + (ceiling - knee) * CSng(1.0 - Math.Exp(-3.0 * overshoot))
                    block(i) = CSng(Math.Sign(a) * reduced)
                End If
            Next
        End Sub

        ' ---- effects --------------------------------------------------------------

        Friend Shared Sub ApplyDistortion(ByVal block As Single(), ByVal count As Integer,
                                           ByVal drive As Single)
            For i As Integer = 0 To count - 1
                block(i) = CSng(Math.Tanh(CDbl(block(i)) * drive))
            Next
        End Sub

        ''' <summary>HELL: hard noise distortion. Doubles the signal, hard-
        ''' clips it at +/-0.9 and injects white noise, so it slams everything
        ''' through a broken-speaker wall.</summary>
        Private Shared _hellNoise As UInt32 = 2463534242UI

        Friend Shared Sub ApplyHell(ByVal block As Single(), ByVal count As Integer)
            For i As Integer = 0 To count - 1
                Dim v As Single = block(i) * 2.0F
                If v > 0.9F Then v = 0.9F
                If v < -0.9F Then v = -0.9F
                ' xorshift noise
                Dim x As UInt32 = _hellNoise
                x = x Xor (x << 13)
                x = x Xor (x >> 17)
                x = x Xor (x << 5)
                _hellNoise = x
                Dim n As Single = (CSng(_hellNoise >> 8) / 8388608.0F) - 1.0F
                block(i) = v + n * 0.15F
            Next
        End Sub

        Private Sub EnvelopePeak(ByVal block As Single(), ByVal count As Integer)
            Dim pk As Single = 0.0F
            For i As Integer = 0 To count - 1
                Dim a As Single = Math.Abs(block(i))
                If a > pk Then pk = a
            Next
            _outPeak = Math.Max(pk, _outPeak * 0.85F)
        End Sub

        Private Shared Function MaxAbs(ByVal block As Single(), ByVal count As Integer) As Single
            Dim pk As Single = 0.0F
            For i As Integer = 0 To count - 1
                Dim a As Single = Math.Abs(block(i))
                If a > pk Then pk = a
            Next
            Return pk
        End Function

        ' ============================================================================
        '  winmm callbacks
        ' ============================================================================

        Private Sub OnWaveInProc(ByVal hwi As IntPtr, ByVal uMsg As Integer,
                                 ByVal dwInstance As IntPtr, ByVal dwParam1 As IntPtr,
                                 ByVal dwParam2 As IntPtr)
            SyncLock _inGate
                If uMsg <> Winmm.WIM_DATA OrElse _closing OrElse _inputSwap Then Return

                Dim idx As Integer = FindCaptureSlot(dwParam1)
                If idx < 0 Then Return
                Dim s As CaptureSlot = _inSlots(idx)

                Dim hdr As Winmm.WAVEHDR = Marshal.PtrToStructure(Of Winmm.WAVEHDR)(s.HdrPtr)
                Dim nBytes As Integer = hdr.dwBytesRecorded
                Dim nSamp As Integer = nBytes \ (2 * _inputChannels)
                If nSamp > 0 Then
                    If _inputChannels = 1 Then
                        For k As Integer = 0 To nSamp - 1
                            _scratchIn(k) = CSng(Marshal.ReadInt16(s.DataPtr, k * 2)) / 32768.0F
                        Next
                    Else
                        ' stereo in, mono downmix
                        For k As Integer = 0 To nSamp - 1
                            Dim l As Integer = Marshal.ReadInt16(s.DataPtr, k * 4)
                            Dim r As Integer = Marshal.ReadInt16(s.DataPtr, k * 4 + 2)
                            _scratchIn(k) = CSng((l + r) \ 2) / 32768.0F
                        Next
                    End If
                    OnCaptureData(_scratchIn, Math.Min(nSamp, _blockSamples))
                End If

                ' Recycle this input buffer for more capture.
                If Winmm.waveInAddBuffer(_waveInH, s.HdrPtr, _hdrSize) <> Winmm.MMSYSERR_NOERROR Then
                    Winmm.waveInUnprepareHeader(_waveInH, s.HdrPtr, _hdrSize)
                    Winmm.waveInPrepareHeader(_waveInH, s.HdrPtr, _hdrSize)
                    Winmm.waveInAddBuffer(_waveInH, s.HdrPtr, _hdrSize)
                End If
            End SyncLock
        End Sub

        Private Sub OnWaveOutProc(ByVal hwo As IntPtr, ByVal uMsg As Integer,
                                  ByVal dwInstance As IntPtr, ByVal dwParam1 As IntPtr,
                                  ByVal dwParam2 As IntPtr)
            SyncLock _gate
                If uMsg <> Winmm.WOM_DONE OrElse _closing Then Return

                Dim idx As Integer = FindPlaySlot(dwParam1)
                If idx < 0 Then Return
                Dim s As PlaySlot = _outSlots(idx)

                Winmm.waveOutUnprepareHeader(_waveOutH, s.HdrPtr, _hdrSize)
                OnNeedBlock(_scratchOut, _blockSamples)
                ConvertFloatsToBytes(_scratchOut, s.DataPtr, _blockSamples)
                UpdateHdrBytes(s, _blockBytes)
                Winmm.waveOutPrepareHeader(_waveOutH, s.HdrPtr, _hdrSize)
                Winmm.waveOutWrite(_waveOutH, s.HdrPtr, _hdrSize)
            End SyncLock
        End Sub

        Private Function FindCaptureSlot(ByVal hdrPtr As IntPtr) As Integer
            If _inSlots Is Nothing Then Return -1
            For i As Integer = 0 To _inSlots.Length - 1
                If _inSlots(i) IsNot Nothing AndAlso _inSlots(i).HdrPtr = hdrPtr Then Return i
            Next
            Return -1
        End Function

        Private Function FindPlaySlot(ByVal hdrPtr As IntPtr) As Integer
            If _outSlots Is Nothing Then Return -1
            For i As Integer = 0 To _outSlots.Length - 1
                If _outSlots(i) IsNot Nothing AndAlso _outSlots(i).HdrPtr = hdrPtr Then Return i
            Next
            Return -1
        End Function

        Private Sub WriteHeader(ByVal s As BufferSlot, ByVal byteLen As Integer)
            Dim hdr As New Winmm.WAVEHDR()
            hdr.lpData = s.DataPtr
            hdr.dwBufferLength = byteLen
            hdr.dwBytesRecorded = 0
            hdr.dwUser = IntPtr.Zero
            hdr.dwFlags = 0
            hdr.dwLoops = 0
            hdr.lpNext = IntPtr.Zero
            hdr.reserved = 0
            Marshal.StructureToPtr(hdr, s.HdrPtr, False)
        End Sub

        Private Sub UpdateHdrBytes(ByVal s As BufferSlot, ByVal byteLen As Integer)
            Dim hdr As Winmm.WAVEHDR = Marshal.PtrToStructure(Of Winmm.WAVEHDR)(s.HdrPtr)
            hdr.dwBufferLength = byteLen
            hdr.dwBytesRecorded = 0
            hdr.dwFlags = 0
            Marshal.StructureToPtr(hdr, s.HdrPtr, False)
        End Sub

        Private Shared Sub ZeroMem(ByVal ptr As IntPtr, ByVal byteLen As Integer)
            For i As Integer = 0 To byteLen - 1
                Marshal.WriteByte(ptr, i, 0)
            Next
        End Sub

        Private Shared Sub ConvertFloatsToBytes(ByVal src As Single(), ByVal dataPtr As IntPtr, ByVal n As Integer)
            For k As Integer = 0 To n - 1
                Dim v As Single = src(k)
                If v > 1.0F Then v = 1.0F
                If v < -1.0F Then v = -1.0F
                Dim s As Short = CShort(Math.Truncate(CDbl(v) * 32767.0))
                Marshal.WriteInt16(dataPtr, k * 2, s)
            Next
        End Sub

        ' ---- buffer slot bookkeeping ------------------------------------------------

        Private MustInherit Class BufferSlot
            Public DataPtr As IntPtr
            Public HdrPtr As IntPtr
        End Class

        Private NotInheritable Class CaptureSlot : Inherits BufferSlot
        End Class

        Private NotInheritable Class PlaySlot : Inherits BufferSlot
        End Class

    End Class

End Namespace