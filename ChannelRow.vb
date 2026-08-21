Option Strict On
Option Explicit On

Imports System
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

''' <summary>
''' One compact channel strip separated by grid lines: grey-alien record
''' button, STOP/PLAY, loop window (START/END), pitch wheel, repeat speed,
''' distortion with amount, HELL, REVERB, quantum pitch filters, volume,
''' sidechain dropdown, a mini level meter and a status line.
''' </summary>
Namespace Looper

    Public Class ChannelRow

        Private Shared ReadOnly Fg As Color = Color.FromArgb(160, 255, 160)
        Private Shared ReadOnly DimFg As Color = Color.FromArgb(110, 210, 110)
        Private Shared ReadOnly Grid As Color = Color.FromArgb(52, 92, 52)

        Private ReadOnly _engine As AudioEngine
        Private ReadOnly _ch As Integer
        Private ReadOnly _name As String

        Private WithEvents _btnRecord As Button
        Private WithEvents _btnStop As Button
        Private WithEvents _btnPlay As Button
        Private WithEvents _trackPitch As TrackBar
        Private WithEvents _trackStart As TrackBar
        Private WithEvents _trackEnd As TrackBar
        Private WithEvents _trackRepeat As TrackBar
        Private WithEvents _trackVol As TrackBar
                Private WithEvents _btnDistort As Button
        Private WithEvents _trackDistort As TrackBar
        Private WithEvents _btnHell As Button
        Private WithEvents _btnReverb As Button
        Private WithEvents _btnDenois As Button
        Private WithEvents _btnDelay As Button
        Private WithEvents _btnFlange As Button
        Private WithEvents _btnTrem As Button
        Private WithEvents _btnCrush As Button
        Private WithEvents _cmbDelay As ComboBox
        Private WithEvents _btnQDown As Button
        Private WithEvents _btnQUp As Button
        Private WithEvents _btnQuant As Button
        Private WithEvents _cmbSide As ComboBox
        Private _lblStatus As Label
        Private _lblPitchVal As Label
        Private _lblStartVal As Label
        Private _lblEndVal As Label
        Private _lblRepeatVal As Label
        Private _lblVolVal As Label
        Private _meter As Panel
        Private _headColor As Color = Fg
        Private _building As Boolean = True
        Private _distortOn As Boolean = False
        Private _hellOn As Boolean = False
        Private _reverbOn As Boolean = False
        Private _denoisOn As Boolean = False
        Private _flangeOn As Boolean = False
        Private _tremOn As Boolean = False
        Private _crushOn As Boolean = False
        Private _delayOn As Boolean = False

        Public Sub New(ByVal engine As AudioEngine, ByVal ch As Integer, ByVal name As String,
                       ByVal x As Integer, ByVal y As Integer, ByVal parent As Control,
                       ByVal baseFont As Font)
            _engine = engine
            _ch = ch
            _name = name

            ' ---- line A ------------------------------------------------------------------
            MakeLabel(parent, x, y + 12, name, baseFont, FontStyle.Bold, 11.0F, Fg)

            _btnRecord = New Button()
            _btnRecord.Text = "O"
            _btnRecord.Font = New Font(baseFont.FontFamily, 18.0F, FontStyle.Bold)
            _btnRecord.Size = New Size(52, 52)
            _btnRecord.Location = New Point(x + 48, y)
            _btnRecord.FlatStyle = FlatStyle.Flat
            _btnRecord.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnRecord.FlatAppearance.MouseOverBackColor = Color.Black
            _btnRecord.BackColor = Color.Black
            _btnRecord.ForeColor = Fg
            parent.Controls.Add(_btnRecord)

            Dim tip As New ToolTip()
            tip.SetToolTip(_btnRecord, "RECORD - 1 s silent count-in")

            _btnStop = MakeButton(parent, "STOP", x + 106, y, 48, 22, baseFont, 9.0F)
            _btnPlay = MakeButton(parent, "PLAY", x + 106, y + 26, 48, 22, baseFont, 9.0F)
            _btnPlay.Enabled = False

            VLine(parent, x + 160, y, 54)

            MakeLabel(parent, x + 166, y + 2, "START", baseFont, FontStyle.Regular, 7.5F, DimFg)
            _trackStart = MakeSmallTrack(parent, x + 166, y + 20, 0, 100, 80)
            _lblStartVal = MakeLabel(parent, x + 250, y + 24, "0%", baseFont,
                                     FontStyle.Regular, 7.0F, DimFg)

            MakeLabel(parent, x + 292, y + 2, "END", baseFont, FontStyle.Regular, 7.5F, DimFg)
            _trackEnd = MakeSmallTrack(parent, x + 292, y + 20, 0, 100, 80)
            _trackEnd.Value = 100
            _lblEndVal = MakeLabel(parent, x + 376, y + 24, "100%", baseFont,
                                   FontStyle.Regular, 7.0F, DimFg)

            VLine(parent, x + 402, y, 54)

            MakeLabel(parent, x + 414, y + 2, "PITCH", baseFont, FontStyle.Regular, 7.5F, DimFg)
            _trackPitch = New GreenTrackBar()
            _trackPitch.Minimum = -24
            _trackPitch.Maximum = 24
            _trackPitch.SmallChange = 1
            _trackPitch.LargeChange = 6
            _trackPitch.TickFrequency = 6
            _trackPitch.Width = 96
            _trackPitch.Location = New Point(x + 446, y)
            parent.Controls.Add(_trackPitch)
            _lblPitchVal = MakeLabel(parent, x + 548, y + 6, "0 st", baseFont,
                                     FontStyle.Bold, 8.0F, Fg)

            MakeLabel(parent, x + 592, y + 2, "REPEAT", baseFont, FontStyle.Regular, 7.5F, DimFg)
            _trackRepeat = MakeSmallTrack(parent, x + 636, y + 20, 25, 400, 88)
            _trackRepeat.Value = 100
            _lblRepeatVal = MakeLabel(parent, x + 730, y + 24, "1.0x", baseFont,
                                      FontStyle.Bold, 8.0F, Fg)

            VLine(parent, x + 764, y, 54)

            _btnDistort = MakeButton(parent, "DISTORT", x + 772, y, 58, 22, baseFont, 7.5F)
            MakeLabel(parent, x + 772, y + 26, "AMOUNT", baseFont, FontStyle.Regular, 6.5F, DimFg)
            _trackDistort = MakeSmallTrack(parent, x + 772, y + 36, 0, 100, 80)

            VLine(parent, x + 946, y, 54)

            _btnHell = MakeButton(parent, "HELL", x + 952, y, 48, 22, baseFont, 8.0F)
            _btnReverb = MakeButton(parent, "REVERB", x + 1008, y, 58, 22, baseFont, 8.0F)
            _btnDenois = MakeButton(parent, "DENOIS", x + 952, y + 26, 62, 22, baseFont, 7.5F)

            ' delay: toggle + note divisions / ping-pong
            _btnDelay = MakeButton(parent, "DELAY", x + 952, y + 48, 46, 22, baseFont, 7.5F)
            _cmbDelay = New ComboBox()
            _cmbDelay.DropDownStyle = ComboBoxStyle.DropDownList
            _cmbDelay.FlatStyle = FlatStyle.Flat
            _cmbDelay.BackColor = Color.Black
            _cmbDelay.ForeColor = Fg
            _cmbDelay.Font = New Font(baseFont.FontFamily, 7.5F)
            _cmbDelay.Items.AddRange(New Object() {"1/2", "1/4", "1/8", "1/16", "1/32", "PINGPONG"})
            _cmbDelay.SelectedIndex = 1
            _cmbDelay.Width = 80
            _cmbDelay.Location = New Point(x + 1006, y + 48)
            parent.Controls.Add(_cmbDelay)

            ' modulation / lo-fi row
            _btnFlange = MakeButton(parent, "FLANGE", x + 952, y + 70, 54, 22, baseFont, 7.5F)
            _btnTrem = MakeButton(parent, "TREM", x + 1014, y + 70, 54, 22, baseFont, 7.5F)
            _btnCrush = MakeButton(parent, "CRUSH", x + 1076, y + 70, 54, 22, baseFont, 7.5F)

            ' ---- line B ------------------------------------------------------------------
            MakeLabel(parent, x + 16, y + 66, "PITCH FX", baseFont, FontStyle.Regular, 8.0F, DimFg)
            _btnQDown = MakeButton(parent, "QDOWN", x + 68, y + 82, 66, 22, baseFont, 8.0F)
            _btnQUp = MakeButton(parent, "QUP", x + 138, y + 82, 66, 22, baseFont, 8.0F)
            _btnQuant = MakeButton(parent, "QUANTUM", x + 208, y + 82, 76, 22, baseFont, 8.0F)
            AddHandler _btnQDown.Click, AddressOf OnQClick
            AddHandler _btnQUp.Click, AddressOf OnQClick
            AddHandler _btnQuant.Click, AddressOf OnQClick
            MakeLabel(parent, x + 296, y + 68, "random every 0.25 s", baseFont,
                      FontStyle.Regular, 7.0F, DimFg)
            MakeLabel(parent, x + 296, y + 84, "Q -24..0  U 0..+24  F -24..+24", baseFont,
                      FontStyle.Regular, 7.0F, DimFg)

            MakeLabel(parent, x + 456, y + 66, "VOL", baseFont, FontStyle.Regular, 8.0F, DimFg)
            _trackVol = MakeSmallTrack(parent, x + 490, y + 80, 0, 12, 86)
            _lblVolVal = MakeLabel(parent, x + 582, y + 84, "0dB", baseFont,
                                   FontStyle.Bold, 8.0F, Fg)

            MakeLabel(parent, x + 630, y + 66, "SIDE", baseFont, FontStyle.Regular, 8.0F, DimFg)
            _cmbSide = New ComboBox()
            _cmbSide.DropDownStyle = ComboBoxStyle.DropDownList
            _cmbSide.FlatStyle = FlatStyle.Flat
            _cmbSide.BackColor = Color.Black
            _cmbSide.ForeColor = Fg
            _cmbSide.Font = New Font(baseFont.FontFamily, 8.0F)
            Dim items As New System.Collections.Generic.List(Of String)()
            items.Add("OFF")
            For i As Integer = 0 To AudioEngine.ChannelCount - 1
                items.Add("CH" & (i + 1).ToString())
            Next
            _cmbSide.Items.AddRange(items.ToArray())
            _cmbSide.SelectedIndex = 0
            _cmbSide.Width = 62
            _cmbSide.Location = New Point(x + 664, y + 80)
            parent.Controls.Add(_cmbSide)

            VLine(parent, x + 736, y + 62, 50)

            MakeLabel(parent, x + 748, y + 96, "L", baseFont, FontStyle.Regular, 8.0F, DimFg)
            _meter = New Panel()
            _meter.BackColor = Color.Black
            _meter.Size = New Size(178, 12)
            _meter.Location = New Point(x + 766, y + 96)
            AddHandler _meter.Paint, AddressOf OnMeterPaint
            parent.Controls.Add(_meter)

            ' ---- status line -----------------------------------------------------------------
            _lblStatus = MakeLabel(parent, x + 16, y + 110, "", baseFont, FontStyle.Regular,
                                   8.0F, Fg)

            _building = False
        End Sub' ============================================================================
        '  UI construction helpers
        ' ============================================================================

        Private Shared Sub VLine(ByVal parent As Control, ByVal x As Integer,
                                 ByVal y As Integer, ByVal h As Integer)
            Dim p As New Panel()
            p.BackColor = Grid
            p.Size = New Size(1, h)
            p.Location = New Point(x, y)
            parent.Controls.Add(p)
        End Sub

        Private Shared Function MakeLabel(ByVal parent As Control, ByVal x As Integer,
                                          ByVal y As Integer, ByVal txt As String,
                                          ByVal baseFont As Font, ByVal style As FontStyle,
                                          ByVal size As Single, ByVal col As Color) As Label
            Dim l As New Label()
            l.Text = txt
            l.Font = New Font(baseFont.FontFamily, size, style)
            l.ForeColor = col
            l.BackColor = Color.Black
            l.Location = New Point(x, y)
            l.AutoSize = True
            parent.Controls.Add(l)
            Return l
        End Function

        Private Shared Function MakeButton(ByVal parent As Control, ByVal txt As String,
                                           ByVal x As Integer, ByVal y As Integer,
                                           ByVal w As Integer, ByVal h As Integer,
                                           ByVal baseFont As Font, ByVal size As Single) As Button
            Dim b As New Button()
            b.Text = txt
            b.Font = New Font(baseFont.FontFamily, size, FontStyle.Bold)
            b.Size = New Size(w, h)
            b.Location = New Point(x, y)
            b.FlatStyle = FlatStyle.Flat
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            b.BackColor = Color.Black
            b.ForeColor = Fg
            parent.Controls.Add(b)
            Return b
        End Function

        Private Shared Function MakeSmallTrack(ByVal parent As Control, ByVal x As Integer,
                                               ByVal y As Integer, ByVal min As Integer,
                                               ByVal max As Integer, ByVal w As Integer) As TrackBar
            Dim t As New GreenTrackBar()
            t.Minimum = min
            t.Maximum = max
            t.Value = min
            t.SmallChange = 1
            t.LargeChange = 5
            t.TickFrequency = Math.Max(1, (max - min) \ 5)
            t.Width = w
            t.Location = New Point(x, y)
            t.Height = 30
            parent.Controls.Add(t)
            Return t
        End Function

        Private Shared Sub SetToggle(ByVal b As Button, ByVal enabled As Boolean)
            If enabled Then
                b.BackColor = Fg
                b.ForeColor = Color.Black
            Else
                b.BackColor = Color.Black
                b.ForeColor = Fg
            End If
        End Sub

        ' ============================================================================
        '  Behavior
        ' ============================================================================

        Private Sub OnRecordClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnRecord.Click
            _engine.BeginRecording(_ch)
        End Sub

        Private Sub OnStopClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnStop.Click
            _engine.StopLoop(_ch)
        End Sub

        Private Sub OnPlayClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnPlay.Click
            _engine.Play(_ch)
        End Sub

        Private Sub OnPitchScroll(ByVal sender As Object, ByVal e As EventArgs) Handles _trackPitch.Scroll
            _engine.SetPitch(_ch, _trackPitch.Value)
        End Sub

        Private Sub OnWindowScroll(ByVal sender As Object, ByVal e As EventArgs) Handles _trackStart.Scroll,
            _trackEnd.Scroll
            _engine.SetLoopWindow(_ch, CSng(_trackStart.Value) / 100.0F, CSng(_trackEnd.Value) / 100.0F)
        End Sub

        Private Sub OnRepeatScroll(ByVal sender As Object, ByVal e As EventArgs) Handles _trackRepeat.Scroll
            _engine.SetRepeatSpeed(_ch, CSng(_trackRepeat.Value) / 100.0F)
        End Sub

        Private Sub OnVolScroll(ByVal sender As Object, ByVal e As EventArgs) Handles _trackVol.Scroll
            _engine.SetChannelVolume(_ch, CSng(-_trackVol.Value))
        End Sub

        Private Sub OnDistortClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnDistort.Click
            _distortOn = Not _distortOn
            _engine.SetDistortion(_ch, _distortOn)
            SetToggle(_btnDistort, _distortOn)
        End Sub

        Private Sub OnHellClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnHell.Click
            _hellOn = Not _hellOn
            _engine.SetHell(_ch, _hellOn)
            SetToggle(_btnHell, _hellOn)
        End Sub

        Private Sub OnReverbClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnReverb.Click
            _reverbOn = Not _reverbOn
            _engine.SetReverb(_ch, _reverbOn)
            SetToggle(_btnReverb, _reverbOn)
        End Sub

        Private Sub OnDenoisClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnDenois.Click
            _denoisOn = Not _denoisOn
            _engine.SetDenois(_ch, _denoisOn)
            SetToggle(_btnDenois, _denoisOn)
        End Sub

        Private Sub OnDelayClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnDelay.Click
            _delayOn = Not _delayOn
            _engine.SetDelayOn(_ch, _delayOn)
            SetToggle(_btnDelay, _delayOn)
        End Sub

        Private Sub OnDelayModeChanged(ByVal sender As Object, ByVal e As EventArgs) Handles _cmbDelay.SelectedIndexChanged
            If _building Then Return
            If _cmbDelay.SelectedIndex = 5 Then
                _engine.SetDelayMode(_ch, 4, True)
            Else
                Dim div As Integer = 2
                Select Case _cmbDelay.SelectedIndex
                    Case 0 : div = 2
                    Case 1 : div = 4
                    Case 2 : div = 8
                    Case 3 : div = 16
                    Case 4 : div = 32
                End Select
                _engine.SetDelayMode(_ch, div, False)
            End If
        End Sub

        Private Sub OnFlangeClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnFlange.Click
            _flangeOn = Not _flangeOn
            _engine.SetFlange(_ch, _flangeOn)
            SetToggle(_btnFlange, _flangeOn)
        End Sub

        Private Sub OnTremClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnTrem.Click
            _tremOn = Not _tremOn
            _engine.SetTremolo(_ch, _tremOn)
            SetToggle(_btnTrem, _tremOn)
        End Sub

        Private Sub OnCrushClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnCrush.Click
            _crushOn = Not _crushOn
            _engine.SetCrush(_ch, _crushOn)
            SetToggle(_btnCrush, _crushOn)
        End Sub

        Private Sub OnDistortAmount(ByVal sender As Object, ByVal e As EventArgs) Handles _trackDistort.Scroll
            _engine.SetDistortionAmount(_ch, CSng(_trackDistort.Value) / 100.0F)
        End Sub

        Private Sub OnQClick(ByVal sender As Object, ByVal e As EventArgs)
            Dim d As Boolean = _engine.QuantDownOn(_ch)
            Dim u As Boolean = _engine.QuantUpOn(_ch)
            Dim f As Boolean = _engine.QuantFullOn(_ch)
            If sender Is _btnQDown Then d = Not d
            If sender Is _btnQUp Then u = Not u
            If sender Is _btnQuant Then f = Not f
            _engine.SetQuant(_ch, f, d, u)
        End Sub

        Private Sub OnSideChanged(ByVal sender As Object, ByVal e As EventArgs) Handles _cmbSide.SelectedIndexChanged
            If _building Then Return
            _engine.SetSidechain(_ch, _cmbSide.SelectedIndex - 1)
        End Sub

        ''' <summary>Mini channel level meter: green bar, red when hot.</summary>
        Private Sub OnMeterPaint(ByVal sender As Object, ByVal e As PaintEventArgs)
            Dim g As Graphics = e.Graphics
            Dim w As Single = CSng(_meter.ClientSize.Width)
            Dim h As Single = CSng(_meter.ClientSize.Height)
            Dim peak As Single = _engine.ChannelPeak(_ch)
            If peak < 0.0F Then peak = 0.0F
            If peak > 1.0F Then peak = 1.0F
            Dim fillW As Single = Math.Max(0.0F, Math.Min(w - 2.0F, (w - 2.0F) * peak))
            If fillW > 0.5F Then
                Dim col As Color = If(peak > 0.9F, Color.FromArgb(255, 80, 60), Fg)
                Using br As New SolidBrush(col)
                    g.FillRectangle(br, 1, 1, fillW, h - 2.0F)
                End Using
            End If
            Using pen As New Pen(Grid)
                g.DrawRectangle(pen, 0, 0, w - 1, h - 1)
            End Using
        End Sub

        ' ============================================================================
        '  Periodic refresh (called from the form's timer)
        ' ============================================================================

        Public Sub Refresh()
            Dim st As LooperState = _engine.GetState(_ch)
            Dim head As Color = Color.FromArgb(185, 190, 200)
            Dim status As String = ""
            Select Case st
                Case LooperState.Idle
                    status = "IDLE"
                Case LooperState.Armed
                    Dim remSecs As Double = CDbl(_engine.ArmedRemainingMs(_ch)) / 1000.0
                    status = String.Format("ARMING {0:F1}s", remSecs)
                    head = Color.FromArgb(255, 170, 60)
                Case LooperState.Recording
                    status = String.Format("REC {0:F2}s", _engine.RecordedSeconds(_ch))
                    head = Color.FromArgb(255, 40, 40)
                Case LooperState.Stopped
                    status = String.Format("STOPPED | LOOP {0:F2}s", _engine.LoopSeconds(_ch))
                Case LooperState.Playing
                    status = String.Format("PLAYING | LOOP {0:F2}s", _engine.LoopSeconds(_ch))
            End Select

            If _engine.HasLoop(_ch) Then
                Dim sp As Integer = CInt(Math.Round(_engine.LoopStartFracOf(_ch) * 100.0))
                Dim ep As Integer = CInt(Math.Round(_engine.LoopEndFracOf(_ch) * 100.0))
                status &= String.Format(" | {0}%-{1}%", sp, ep)
                Dim q As New System.Collections.Generic.List(Of String)()
                If _engine.QuantDownOn(_ch) Then q.Add("QDOWN")
                If _engine.QuantUpOn(_ch) Then q.Add("QUP")
                If _engine.QuantFullOn(_ch) Then q.Add("QUANTUM")
                If q.Count > 0 Then status &= " | " & String.Join("+", q.ToArray())
            End If
            status &= String.Format(" | PITCH {0}", _engine.PitchOf(_ch))
            status &= String.Format(" | {0:F1}x", _engine.RepeatSpeedOf(_ch))
            status &= String.Format(" | {0:F0}dB", _engine.ChannelVolumeDbOf(_ch))

            Dim saved As String = _engine.LastSavedName(_ch)
            If saved.Length > 0 Then status &= " | SAVED " & saved

            _lblStatus.Text = _name & "  " & status
            _lblStatus.ForeColor = If(st = LooperState.Recording, Color.FromArgb(255, 120, 120),
                                 If(st = LooperState.Playing, Color.FromArgb(120, 255, 210),
                                    Fg))

            If _headColor <> head Then
                _headColor = head
                _btnRecord.ForeColor = head
            End If

            _btnPlay.Enabled = _engine.HasLoop(_ch)
            If st = LooperState.Playing Then
                _btnPlay.BackColor = Fg
                _btnPlay.ForeColor = Color.Black
            Else
                _btnPlay.BackColor = Color.Black
                _btnPlay.ForeColor = Fg
            End If

            Dim tOn As Boolean = _engine.DistortOnOf(_ch)
            Dim hOn As Boolean = _engine.HellOnOf(_ch)
            Dim rOn As Boolean = _engine.ReverbOnOf(_ch)
            Dim dOn2 As Boolean = _engine.DenoisOnOf(_ch)
            Dim dlyOn As Boolean = _engine.DelayOnOf(_ch)
            Dim fOn As Boolean = _engine.FlangeOnOf(_ch)
            Dim tOn2 As Boolean = _engine.TremoloOnOf(_ch)
            Dim cOn As Boolean = _engine.CrushOnOf(_ch)
            _distortOn = tOn
            _hellOn = hOn
            _reverbOn = rOn
            _denoisOn = dOn2
            _delayOn = dlyOn
            _flangeOn = fOn
            _tremOn = tOn2
            _crushOn = cOn
            SetToggle(_btnDistort, tOn)
            SetToggle(_btnHell, hOn)
            SetToggle(_btnReverb, rOn)
            SetToggle(_btnDenois, dOn2)
            SetToggle(_btnDelay, dlyOn)
            SetToggle(_btnFlange, fOn)
            SetToggle(_btnTrem, tOn2)
            SetToggle(_btnCrush, cOn)

            ' delay dropdown follows the engine
            Dim dIdx As Integer = 1
            If _engine.DelayPingPongOf(_ch) Then
                dIdx = 5
            Else
                Select Case _engine.DelayDivOf(_ch)
                    Case 2 : dIdx = 0
                    Case 4 : dIdx = 1
                    Case 8 : dIdx = 2
                    Case 16 : dIdx = 3
                    Case 32 : dIdx = 4
                End Select
            End If
            If _cmbDelay.SelectedIndex <> dIdx Then _cmbDelay.SelectedIndex = dIdx

            SetToggle(_btnQDown, _engine.QuantDownOn(_ch))
            SetToggle(_btnQUp, _engine.QuantUpOn(_ch))
            SetToggle(_btnQuant, _engine.QuantFullOn(_ch))

            Dim sv As Integer = CInt(Math.Round(_engine.LoopStartFracOf(_ch) * 100.0))
            Dim ev As Integer = CInt(Math.Round(_engine.LoopEndFracOf(_ch) * 100.0))
            If _trackStart.Value <> sv Then _trackStart.Value = sv
            If _trackEnd.Value <> ev Then _trackEnd.Value = ev
            _lblStartVal.Text = sv.ToString() & "%"
            _lblEndVal.Text = ev.ToString() & "%"
            _lblPitchVal.Text = _engine.PitchOf(_ch).ToString() & " st"
            _lblRepeatVal.Text = _engine.RepeatSpeedOf(_ch).ToString("0.0") & "x"
            _lblVolVal.Text = _engine.ChannelVolumeDbOf(_ch).ToString("0") & "dB"

            Dim si As Integer = _engine.SidechainOf(_ch) + 1
            If _cmbSide.SelectedIndex <> si Then _cmbSide.SelectedIndex = si

            _meter.Invalidate()
        End Sub

    End Class

End Namespace