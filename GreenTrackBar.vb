Option Strict On
Option Explicit On

Imports System
Imports System.Drawing
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

''' <summary>
''' TrackBar whose thumb is painted terminal green (the system thumb is grey).
''' The base control keeps all behaviour; after each repaint the thumb is
''' overdrawn with a green knob.
''' </summary>
Namespace Looper

    Public Class GreenTrackBar
        Inherits TrackBar

        <StructLayout(LayoutKind.Sequential)>
        Private Structure WinRect
            Public Left As Integer
            Public Top As Integer
            Public Right As Integer
            Public Bottom As Integer
        End Structure

        <DllImport("user32.dll")>
        Private Shared Function SendMessage(ByVal hWnd As IntPtr, ByVal msg As Integer,
                                            ByVal wParam As IntPtr, ByRef lParam As WinRect) As Integer
        End Function

        Private Const WM_PAINT As Integer = 15
        Private Const TBM_GETTHUMBRECT As Integer = &H414 ' WM_USER + 20

        Protected Overrides Sub WndProc(ByRef m As Message)
            MyBase.WndProc(m)
            If m.Msg = WM_PAINT Then OverlayKnob()
        End Sub

        Private Sub OverlayKnob()
            Dim r As New WinRect()
            If SendMessage(Me.Handle, TBM_GETTHUMBRECT, IntPtr.Zero, r) = 0 Then Return
            Dim w As Integer = r.Right - r.Left
            Dim h As Integer = r.Bottom - r.Top
            If w < 1 OrElse h < 1 Then Return
            Using g As Graphics = Me.CreateGraphics()
                Using brush As New SolidBrush(Color.FromArgb(160, 255, 160))
                    g.FillRectangle(brush, r.Left, r.Top, w, h)
                End Using
                Using pen As New Pen(Color.FromArgb(70, 120, 70))
                    g.DrawRectangle(pen, r.Left, r.Top, w - 1, h - 1)
                End Using
            End Using
        End Sub

    End Class

End Namespace