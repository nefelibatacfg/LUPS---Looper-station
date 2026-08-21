Option Strict On
Option Explicit On

Imports System

''' <summary>
''' Continuous playback of a recorded loop with:
'''  - loop-division (play only the first 1/N of the recorded buffer),
'''  - pitch shifting via playback-rate resampling (varispeed, -24..+24 semitones),
'''  - a click-free crossfade at the loop seam (the recorded tail overlaps the
'''    recorded head so the buffered loop becomes continuous).
'''
''' Position model (one cycle has C = M - X output samples, M = loop length in
''' source samples, X = crossfade length):
'''   phase p in [0, M-2X)      -> source sample  X + p          (plain middle)
'''   phase p in [M-2X, C)  =>  t = p-(M-2X), w = t/X
'''                             -> lerp( src(M-X+t)*(1-w) + src(t)*w )
''' Every boundary is sample-continuous, so there is no click at the wrap point.
''' </summary>
Namespace Looper

    Friend Class LoopGenerator

        Private _src As Single() = Nothing
        Private _srcStart As Integer = 0     ' window start inside the source
        Private _m As Integer = 0            ' loop domain length (source samples)
        Private _x As Integer = 0            ' crossfade length (source samples)
        Private _cyc As Integer = 0          ' output samples per cycle = M - X
        Private _pos As Double = 0.0         ' read cursor (source coordinates)
        Private _baseRate As Double = 1.0    ' 2^(semitones/12)
        Private _speed As Double = 1.0       ' repeat multiplier (0.25..8)
        Private _rate As Double = 1.0        ' baseRate * speed

        ''' <summary>Reconfigures the loop around a window of the recorded
        ''' take: positions [windowStart, windowStart+windowLen) form the
        ''' loop domain. crossfade = crossfade length in samples.</summary>
        Public Sub Configure(ByVal src As Single(), ByVal windowStart As Integer,
                             ByVal windowLen As Integer, ByVal crossfade As Integer,
                             ByVal pitchSemis As Integer)
            _src = src
            _srcStart = Math.Max(0, windowStart)
            If src Is Nothing OrElse windowLen < 2 OrElse _srcStart >= src.Length Then
                _m = 0 : _x = 0 : _cyc = 0 : _pos = 0.0
                Return
            End If
            Dim mm As Integer = windowLen
            Dim maxLen As Integer = src.Length - _srcStart
            If mm > maxLen Then mm = maxLen
            _m = mm
            _x = Math.Min(crossfade, _m \ 4)
            If _x < 1 Then _x = 0
            _cyc = _m - _x
            If _pos >= _cyc Then _pos = _pos Mod _cyc
            SetPitch(pitchSemis)
        End Sub

        Public Sub SetPitch(ByVal pitchSemis As Integer)
            _baseRate = Math.Pow(2.0, CDbl(pitchSemis) / 12.0)
            _rate = _baseRate * _speed
        End Sub

        ''' <summary>Independent repeat-speed multiplier (0.25 = super slow,
        ''' 4..8 = very fast); multiplies the pitch-derived rate.</summary>
        Public Sub SetRepeat(ByVal speed As Double)
            If speed <= 0.0 Then speed = 0.25
            If speed > 8.0 Then speed = 8.0
            _speed = speed
            _rate = _baseRate * _speed
        End Sub

        Public Sub Reset()
            _pos = 0.0
        End Sub

        Public ReadOnly Property CycleSamples As Integer
            Get
                Return _cyc
            End Get
        End Property

        ''' <summary>One loop cycle measured in OUTPUT samples at the current
        ''' pitch rate (used by the ADSR envelope timing).</summary>
        Public ReadOnly Property CycleLengthInOutputSamples As Double
            Get
                If _cyc < 1 OrElse _rate <= 0.0 Then Return 0.0
                Return CDbl(_cyc) / _rate
            End Get
        End Property

        Public Sub Read(ByVal dest As Single(), ByVal count As Integer)
            If _src Is Nothing OrElse _m < 2 OrElse _cyc < 1 Then
                Array.Clear(dest, 0, count)
                Return
            End If
            For k As Integer = 0 To count - 1
                Dim p As Double = _pos
                If p >= _cyc Then p = p Mod _cyc
                Dim v As Single
                If _x = 0 Then
                    v = SampleLerp(p)
                ElseIf p < _m - 2 * _x Then
                    v = SampleLerp(_x + p)
                Else
                    Dim t As Double = p - (_m - 2 * _x)
                    Dim w As Double = t / _x
                    Dim a As Single = SampleLerp(_m - _x + t)
                    Dim b As Single = SampleLerp(t)
                    v = CSng(a * (1.0 - w) + b * w)
                End If
                dest(k) = v
                _pos += _rate
            Next
        End Sub

        Private Function SampleLerp(ByVal pos As Double) As Single
            Dim i As Integer = CInt(Math.Floor(pos))
            If i < 0 Then i = 0
            If i >= _m - 1 Then Return _src(_srcStart + _m - 1)
            Dim f As Double = pos - i
            Return CSng(_src(_srcStart + i) * (1.0 - f) + _src(_srcStart + i + 1) * f)
        End Function

    End Class

End Namespace