Option Strict On
Option Explicit On

Imports System

''' <summary>
''' Channel denoiser: spectral subtraction with a rolling learned noise
''' profile, kept from the quietest frames of the stream. 512-point FFT,
''' Hann window, 50% overlap-add, half-a-frame of processing delay.
''' </summary>
Namespace Looper

    ''' <summary>Radix-2 iterative FFT on separate real/imag arrays.</summary>
    Friend Class FftRadix2

        Private ReadOnly _n As Integer
        Private ReadOnly _bits As Integer
        Private ReadOnly _rev As Integer()

        Public Sub New(ByVal n As Integer)
            _n = n
            _bits = 0
            Dim v As Integer = n
            While v > 1
                v = v >> 1
                _bits += 1
            End While
            _rev = New Integer(n - 1) {}
            For i As Integer = 0 To n - 1
                Dim r As Integer = 0
                For s As Integer = 0 To _bits - 1
                    r = (r << 1) Or ((i >> s) And 1)
                Next
                _rev(i) = r
            Next
        End Sub

        ''' <summary>In-place transform; inverse divides by N.</summary>
        Public Sub Transform(ByVal re As Single(), ByVal im As Single(), ByVal inverse As Boolean)
            For i As Integer = 0 To _n - 1
                Dim r As Integer = _rev(i)
                If r > i Then
                    Dim tr As Single = re(i) : re(i) = re(r) : re(r) = tr
                    Dim ti As Single = im(i) : im(i) = im(r) : im(r) = ti
                End If
            Next
            Dim len As Integer = 2
            While len <= _n
                Dim ang As Double = 2.0 * Math.PI / CDbl(len) * If(inverse, 1.0, -1.0)
                Dim wr As Single = CSng(Math.Cos(ang))
                Dim wi As Single = CSng(Math.Sin(ang))
                Dim half As Integer = len \ 2
                For i As Integer = 0 To _n - 1 Step len
                    Dim wRe As Single = 1.0F
                    Dim wIm As Single = 0.0F
                    For j As Integer = 0 To half - 1
                        Dim uRe As Single = re(i + j)
                        Dim uIm As Single = im(i + j)
                        Dim vRe As Single = re(i + j + half) * wRe - im(i + j + half) * wIm
                        Dim vIm As Single = re(i + j + half) * wIm + im(i + j + half) * wRe
                        re(i + j) = uRe + vRe
                        im(i + j) = uIm + vIm
                        re(i + j + half) = uRe - vRe
                        im(i + j + half) = uIm - vIm
                        Dim nwr As Single = wRe * wr - wIm * wi
                        wIm = wRe * wi + wIm * wr
                        wRe = nwr
                    Next
                Next
                len = len * 2
            End While
            If inverse Then
                For i As Integer = 0 To _n - 1
                    re(i) = re(i) / CSng(_n)
                    im(i) = im(i) / CSng(_n)
                Next
            End If
        End Sub

    End Class

    ''' <summary>Spectral subtractor with a self-taught noise profile.</summary>
    Friend Class ChannelDenoiser

        Private Const N As Integer = 512
        Private Const Hop As Integer = N \ 2
        Private Const SubtDb As Single = 1.5F

        Private ReadOnly _inBuf As Single() = New Single(N - 1) {}
        Private _frameStart As Integer = 0
        Private _pending As Integer = 0
        Private ReadOnly _outBuf As Single() = New Single(N + Hop - 1) {}
        Private ReadOnly _wBuf As Single() = New Single(N + Hop - 1) {}
        Private _head As Integer = 0
        Private _avail As Integer = 0
        Private ReadOnly _win As Single() = New Single(N - 1) {}
        Private ReadOnly _noise As Double() = New Double(N - 1) {}
        Private ReadOnly _frameRms As Single() = New Single(63) {}
        Private _frameIdx As Integer = 0
        Private _frameCnt As Integer = 0
        Private _learning As Boolean = True
        ''' <summary>Test helper: skips the subtraction to measure the raw
        ''' window/FFT/OLA path.</summary>
        Public SuppressOn As Boolean = True
        Private ReadOnly _fft As New FftRadix2(N)
        Private ReadOnly _re As Single() = New Single(N - 1) {}
        Private ReadOnly _im As Single() = New Single(N - 1) {}

        Public Sub New()
            For i As Integer = 0 To N - 1
                ' sine window: its square sums to a constant at 50% overlap
                _win(i) = CSng(Math.Sin(Math.PI * (CDbl(i) + 0.5) / CDbl(N)))
            Next
        End Sub

        Public Sub Reset()
            Array.Clear(_inBuf, 0, N)
            Array.Clear(_outBuf, 0, _outBuf.Length)
            Array.Clear(_wBuf, 0, _wBuf.Length)
            Array.Clear(_noise, 0, N)
            Array.Clear(_frameRms, 0, 64)
            _frameStart = 0
            _pending = 0
            _head = 0
            _avail = 0
            _frameIdx = 0
            _frameCnt = 0
            _learning = True
        End Sub

        ''' <summary>Average learned profile magnitude (test helper).</summary>
        Public ReadOnly Property NoiseAvg As Double
            Get
                Dim s As Double = 0.0
                For k As Integer = 0 To N \ 2
                    s += _noise(k)
                Next
                Return s / CDbl(N \ 2 + 1)
            End Get
        End Property

        ''' <summary>Processes a block in place; adds N/2 samples of delay.</summary>
        Public Sub ProcessBlock(ByVal dest As Single(), ByVal count As Integer)
            ' drain first (frees the FIFO head before new frames are appended),
            ' divided by the accumulated window weight (unity gain)
            For i As Integer = 0 To count - 1
                If _head < _avail Then
                    Dim w As Single = _wBuf(_head)
                    If w > 0.000001F Then
                        dest(i) = _outBuf(_head) / w
                    Else
                        dest(i) = 0.0F
                    End If
                    _outBuf(_head) = 0.0F
                    _wBuf(_head) = 0.0F
                    _head += 1
                Else
                    dest(i) = 0.0F
                End If
            Next
            If _head > Hop Then Compact()

            ' feed
            For i As Integer = 0 To count - 1
                _inBuf((_frameStart + _pending) Mod N) = dest(i)
                _pending += 1
            Next

            ' process complete frames
            While _pending >= N
                Dim index As Integer = _frameStart
                Dim rms As Double = 0.0
                For j As Integer = 0 To N - 1
                    Dim v As Single = _inBuf(index) * _win(j)
                    _re(j) = v
                    _im(j) = 0.0F
                    rms += CDbl(v) * CDbl(v)
                    index = (index + 1) Mod N
                Next
                rms = Math.Sqrt(rms / CDbl(N))

                ' learn the noise profile from the quietest quarter of recent frames
                _frameRms(_frameIdx) = CSng(rms)
                _frameIdx = (_frameIdx + 1) Mod 64
                If _frameCnt < 64 Then _frameCnt += 1
                Dim sortBuf(_frameCnt - 1) As Single
                Array.Copy(_frameRms, sortBuf, _frameCnt)
                Array.Sort(sortBuf)
                Dim q1 As Single = sortBuf(_frameCnt \ 4)
                If _learning AndAlso rms <= q1 Then
                    _fft.Transform(_re, _im, False)
                    For k As Integer = 0 To N \ 2
                        Dim mag As Double = Math.Sqrt(CDbl(_re(k)) * CDbl(_re(k)) +
                                                      CDbl(_im(k)) * CDbl(_im(k)))
                        _noise(k) = _noise(k) * 0.9 + mag * 0.1
                    Next
                    ' back to transform domain for suppression below
                    Array.Clear(_im, 0, N)
                    For j As Integer = 0 To N - 1
                        _re(j) = _inBuf((_frameStart + j) Mod N) * _win(j)
                    Next
                End If

                _fft.Transform(_re, _im, False)
                If SuppressOn Then
                    For k As Integer = 0 To N \ 2
                        Dim mag As Double = Math.Sqrt(CDbl(_re(k)) * CDbl(_re(k)) +
                                                      CDbl(_im(k)) * CDbl(_im(k)))
                        Dim pha As Double = Math.Atan2(CDbl(_im(k)), CDbl(_re(k)))
                        Dim magN As Double = mag - SubtDb * _noise(k)
                        If magN < 0.0 Then magN = 0.0
                        _re(k) = CSng(magN * Math.Cos(pha))
                        _im(k) = CSng(magN * Math.Sin(pha))
                        If k > 0 AndAlso k < N \ 2 Then
                            _re(N - k) = _re(k)
                            _im(N - k) = -_im(k)
                        End If
                    Next
                End If
                _fft.Transform(_re, _im, True)

                ' overlap-add: the frame lands at the FIFO tail, hop-aligned
                For j As Integer = 0 To N - 1
                    If _avail + j >= _outBuf.Length Then Compact()
                    Dim wp As Single = _win(j) * _win(j)
                    _outBuf(_avail + j) += _re(j) * _win(j)
                    _wBuf(_avail + j) += wp
                Next
                _avail += Hop

                _frameStart = (_frameStart + Hop) Mod N
                _pending -= Hop
            End While

            ' profile locks once the initial learning window is full
            If _learning AndAlso _frameCnt >= 64 Then _learning = False

            ' drain, divided by the accumulated window weight (unity gain)
            For i As Integer = 0 To count - 1
                If _head < _avail Then
                    Dim w As Single = _wBuf(_head)
                    If w > 0.000001F Then
                        dest(i) = _outBuf(_head) / w
                    Else
                        dest(i) = 0.0F
                    End If
                    _outBuf(_head) = 0.0F
                    _wBuf(_head) = 0.0F
                    _head += 1
                Else
                    dest(i) = 0.0F
                End If
            Next
            If _head > Hop Then Compact()
        End Sub

        Private Sub Compact()
            If _head <= 0 Then Return
            Dim n As Integer = _avail - _head
            If n > 0 Then
                Array.Copy(_outBuf, _head, _outBuf, 0, n)
                Array.Copy(_wBuf, _head, _wBuf, 0, n)
            End If
            Array.Clear(_outBuf, n, _head)
            Array.Clear(_wBuf, n, _head)
            _avail = n
            _head = 0
        End Sub

    End Class

End Namespace