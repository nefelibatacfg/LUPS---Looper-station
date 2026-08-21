Option Strict On
Option Explicit On

Imports System

''' <summary>
''' Thread-safe fixed-capacity ring of single-precision floats used to pass
''' live microphone audio from the capture thread to the playback thread.
''' </summary>
Namespace Looper

    Friend Class FloatRing

        Private ReadOnly _sync As New Object()
        Private ReadOnly _buf As Single()
        Private _head As Integer
        Private _count As Integer

        Public Sub New(ByVal capacity As Integer)
            If capacity < 1 Then capacity = 1
            _buf = New Single(capacity - 1) {}
        End Sub

        Public Sub Clear()
            SyncLock _sync
                _head = 0
                _count = 0
            End SyncLock
        End Sub

        ''' <summary>
        ''' Appends n samples from src(0..n-1), dropping the oldest samples if
        ''' the ring fills up so latency never grows.
        ''' </summary>
        Public Sub Push(ByVal src As Single(), ByVal n As Integer)
            If n <= 0 OrElse src Is Nothing Then Return
            SyncLock _sync
                PushUnsafe(src, 0, n)
            End SyncLock
        End Sub

        Private Sub PushUnsafe(ByVal src As Single(), ByVal off As Integer, ByVal n As Integer)
            If n > _buf.Length Then
                off = off + n - _buf.Length
                n = _buf.Length
            End If
            Dim free As Integer = _buf.Length - _count
            If n > free Then
                Dim drop As Integer = n - free
                _head = (_head + drop) Mod _buf.Length
                _count -= drop
            End If
            Dim p As Integer = (_head + _count) Mod _buf.Length
            Dim first As Integer = Math.Min(n, _buf.Length - p)
            Array.Copy(src, off, _buf, p, first)
            If first < n Then
                Array.Copy(src, off + first, _buf, 0, n - first)
            End If
            _count += n
        End Sub

        ''' <summary>
        ''' Removes up to n samples into dest(0..n-1); the remainder of dest is
        ''' zeroed (noise-free underrun -> silence).
        ''' </summary>
        Public Sub Pop(ByVal dest As Single(), ByVal n As Integer)
            SyncLock _sync
                Dim take As Integer = Math.Min(n, _count)
                Dim first As Integer = Math.Min(take, _buf.Length - _head)
                Array.Copy(_buf, _head, dest, 0, first)
                If first < take Then
                    Array.Copy(_buf, 0, dest, first, take - first)
                End If
                _head = (_head + take) Mod _buf.Length
                _count -= take
                If take < n Then Array.Clear(dest, take, n - take)
            End SyncLock
        End Sub

    End Class

End Namespace
