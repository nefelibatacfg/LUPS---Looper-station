Option Strict On
Option Explicit On

Imports System

''' <summary>
''' Per-channel delay: a 5-second circular line. Normal mode echoes after
''' loopLen/div samples with feedback; ping-pong mode taps at loopLen/4 and
''' loopLen/2 with opposite polarity so the echo bounces back and forth.
''' </summary>
Namespace Looper

    Friend Class DelayFx

        Private Const MaxSamples As Integer = 220500     ' 5 s at 44.1 kHz
        Private ReadOnly _buf As Single() = New Single(MaxSamples - 1) {}
        Private _pos As Integer = 0

        Public Sub Reset()
            Array.Clear(_buf, 0, MaxSamples)
            _pos = 0
        End Sub

        Public Sub ProcessBlock(ByVal block As Single(), ByVal count As Integer,
                                ByVal baseSamples As Integer, ByVal pingPong As Boolean)
            If baseSamples < 1 Then baseSamples = 1
            If baseSamples > MaxSamples - 2 Then baseSamples = MaxSamples - 2
            For i As Integer = 0 To count - 1
                Dim x As Single = block(i)
                Dim t1 As Single = _buf(ModPos(_pos - baseSamples))
                Dim wet As Single
                If pingPong Then
                    Dim t2 As Single = _buf(ModPos(_pos - 2 * baseSamples))
                    wet = t1 * 0.55F - t2 * 0.30F
                    _buf(_pos) = x + t1 * 0.50F
                Else
                    wet = t1 * 0.60F
                    _buf(_pos) = x + t1 * 0.55F
                End If
                block(i) = x + wet
                _pos = (_pos + 1) Mod MaxSamples
            Next
        End Sub

        Private Shared Function ModPos(ByVal v As Integer) As Integer
            Dim r As Integer = v Mod MaxSamples
            If r < 0 Then r += MaxSamples
            Return r
        End Function

    End Class

End Namespace