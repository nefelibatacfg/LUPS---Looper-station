Option Strict On
Option Explicit On

Imports System
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.IO
Imports System.Runtime.InteropServices
Imports System.Windows.Forms

''' <summary>
''' LUPS: a borderless, all-black, terminal-green 4-channel looper divided by
''' a subtle grid. Channel strips (compact controls), a master bus with five
''' effect toggles, volume, a 3-band EQ, an animated green-to-red output
''' meter, a RESET button and a scrollable FILES panel.
''' </summary>
Namespace Looper

    Public Class StationForm
        Inherits Form

        Private Shared ReadOnly Fg As Color = Color.FromArgb(160, 255, 160)
        Private Shared ReadOnly DimFg As Color = Color.FromArgb(110, 210, 110)
        Private Shared ReadOnly Grid As Color = Color.FromArgb(52, 92, 52)

        <DllImport("user32.dll")>
        Private Shared Function ReleaseCapture() As Boolean
        End Function

        <DllImport("user32.dll")>
        Private Shared Function SendMessage(ByVal hWnd As IntPtr, ByVal msg As Integer,
                                            ByVal wParam As Integer, ByVal lParam As Integer) As Integer
        End Function

        Private ReadOnly _engine As New AudioEngine()
        Private WithEvents _timer As Timer
        Private WithEvents _btnClose As Button
        Private WithEvents _btnReset As Button
        Private WithEvents _btnMasterHell As Button
        Private WithEvents _trackMasterVol As TrackBar
        Private WithEvents _trackEqLow As TrackBar
        Private WithEvents _trackEqMid As TrackBar
        Private WithEvents _trackEqHigh As TrackBar
        Private WithEvents _trackCut As TrackBar
        Private _btnMasterHigh12 As Button
        Private _btnMasterHigh24 As Button
        Private _lblCut As Label
        Private WithEvents _cmbIn As ComboBox
        Private WithEvents _lstLoops As ListBox
        Private WithEvents _lstMasters As ListBox
        Private WithEvents _btnFileDelete As Button
        Private WithEvents _btnFileDeleteAll As Button
        Private WithEvents _btnMasterDelete As Button
        Private WithEvents _btnMasterDeleteAll As Button
        Private _labelMasterVol As Label
        Private _lblEq As Label
        Private _lblFileCount As Label
        Private WithEvents _btnMasterRec As Button
        Private _lblMasterRec As Label
        Private _row1 As ChannelRow
        Private _row2 As ChannelRow
        Private _row3 As ChannelRow
        Private _row4 As ChannelRow
        Private _masterButtons As Button()
        Private _meter As Panel
        Private _lblDb As Label
        Private _lblMic As Label
        Private _fileTick As Integer = 0
        Private _fileList As String() = New String() {}
        Private _masterList As String() = New String() {}
        Private _monoFont As Font
        Private _retroFont As Font

        Public Sub New()
            _monoFont = ChooseMonoFont(11.0F)
            _retroFont = ChooseRetroFont(36.0F)
            Me.Text = "LUPS"
            Me.BackColor = Color.Black
            Me.ForeColor = Fg
            Me.Font = _monoFont
            Me.ClientSize = New Size(1452, 880)
            Me.FormBorderStyle = FormBorderStyle.None
            Me.ShowIcon = False
            Me.StartPosition = FormStartPosition.CenterScreen

            BuildUi()
            RefreshFiles()

            Dim err As String = _engine.Open()
            If err IsNot Nothing Then
                _lblMic.Text = "MIC   : ERROR - " & err
            ElseIf Not _engine.HasInput Then
                _lblMic.Text = "MIC   : NOT FOUND - recording disabled"
            Else
                _lblMic.Text = "MIC   : READY"
            End If

            For i As Integer = 0 To _engine.InputDeviceCount - 1
                _cmbIn.Items.Add(_engine.InputDeviceName(i))
            Next
            _cmbIn.Enabled = _engine.InputDeviceCount > 0
            If _engine.CurrentInputDevice >= 0 AndAlso _engine.CurrentInputDevice < _cmbIn.Items.Count Then
                _cmbIn.SelectedIndex = _engine.CurrentInputDevice
            End If

            _timer = New Timer()
            _timer.Interval = 50
            _timer.Start()
        End Sub

        Private Shared Function ChooseMonoFont(ByVal size As Single) As Font
            For Each name As String In {"Consolas", "Lucida Console", "Courier New"}
                Try
                    Dim fam As New FontFamily(name)
                    If fam.IsStyleAvailable(FontStyle.Regular) Then
                        Return New Font(fam, size)
                    End If
                Catch ex As Exception
                End Try
            Next
            Return New Font(FontFamily.GenericMonospace, size)
        End Function

        Private Shared Function ChooseRetroFont(ByVal size As Single) As Font
            For Each name As String In {"Fixedsys", "Terminal", "MS Gothic",
                                        "Lucida Console", "Courier New"}
                Try
                    Dim fam As New FontFamily(name)
                    If fam.IsStyleAvailable(FontStyle.Regular) Then
                        Return New Font(fam, size, FontStyle.Bold)
                    End If
                Catch ex As Exception
                End Try
            Next
            Return New Font(FontFamily.GenericMonospace, size)
        End Function

        Private Shared Function MakeEqTrack(ByVal x As Integer, ByVal y As Integer,
                                            ByVal w As Integer) As TrackBar
            Dim t As New GreenTrackBar()
            t.Minimum = 0
            t.Maximum = 24
            t.Value = 12
            t.SmallChange = 1
            t.LargeChange = 4
            t.TickFrequency = 6
            t.Width = w
            t.Location = New Point(x, y)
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

        Private Function MakeMasterButton(ByVal text As String, ByVal tag As String,
                                                 ByVal x As Integer, ByVal y As Integer) As Button
            Dim b As New Button()
            b.Text = text
            b.Tag = tag
            b.Font = New Font(ChooseMonoFont(8.0F).FontFamily, 8.0F, FontStyle.Bold)
            b.Size = New Size(64, 24)
            b.Location = New Point(x, y)
            b.FlatStyle = FlatStyle.Flat
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            b.BackColor = Color.Black
            b.ForeColor = Fg
            AddHandler b.Click, AddressOf OnMasterClick
            Return b
        End Function

        Private Function LoopsDir() As String
            Return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Loops")
        End Function' ============================================================================
        '  UI construction
        ' ============================================================================

        Private Sub BuildUi()
            ' ---- header -------------------------------------------------------------
            Dim title As New Label()
            title.Text = "LUPS"
            title.Font = _retroFont
            title.ForeColor = Fg
            title.BackColor = Color.Black
            title.Location = New Point(24, 8)
            title.AutoSize = True
            Me.Controls.Add(title)

            Dim subLbl As New Label()
            subLbl.Text = "LOOPER STATION   4 CHANNELS + MASTER BUS"
            subLbl.Font = New Font(_monoFont.FontFamily, 10.0F)
            subLbl.ForeColor = DimFg
            subLbl.BackColor = Color.Black
            subLbl.Location = New Point(24, 58)
            subLbl.AutoSize = True
            Me.Controls.Add(subLbl)

            _lblMic = New Label()
            _lblMic.Font = New Font(_monoFont.FontFamily, 8.5F)
            _lblMic.ForeColor = DimFg
            _lblMic.BackColor = Color.Black
            _lblMic.Location = New Point(986, 56)
            _lblMic.AutoSize = False
            _lblMic.Size = New Size(190, 18)
            _lblMic.AutoEllipsis = True
            _lblMic.TextAlign = ContentAlignment.MiddleLeft
            Me.Controls.Add(_lblMic)

            ' input device chooser (mic, Stereo Mix, ...)
            Dim inLbl As New Label()
            inLbl.Text = "IN"
            inLbl.Font = New Font(_monoFont.FontFamily, 9.0F, FontStyle.Bold)
            inLbl.ForeColor = Fg
            inLbl.BackColor = Color.Black
            inLbl.Location = New Point(986, 26)
            inLbl.AutoSize = True
            Me.Controls.Add(inLbl)

            _cmbIn = New ComboBox()
            _cmbIn.DropDownStyle = ComboBoxStyle.DropDownList
            _cmbIn.FlatStyle = FlatStyle.Flat
            _cmbIn.BackColor = Color.Black
            _cmbIn.ForeColor = Fg
            _cmbIn.Font = New Font(_monoFont.FontFamily, 8.5F)
            _cmbIn.Width = 170
            _cmbIn.Location = New Point(1010, 22)
            Me.Controls.Add(_cmbIn)

            ' close button (no window border, so we draw our own)
            _btnClose = New Button()
            _btnClose.Text = "X"
            _btnClose.Font = New Font(_monoFont.FontFamily, 10.0F, FontStyle.Bold)
            _btnClose.Size = New Size(32, 28)
            _btnClose.Location = New Point(1276, 8)
            _btnClose.FlatStyle = FlatStyle.Flat
            _btnClose.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnClose.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            _btnClose.BackColor = Color.Black
            _btnClose.ForeColor = Fg
            Me.Controls.Add(_btnClose)

            ' ---- channels -------------------------------------------------------------
            _row1 = New ChannelRow(_engine, 0, "CH1", 16, 80, Me, _monoFont)
            _row2 = New ChannelRow(_engine, 1, "CH2", 16, 218, Me, _monoFont)
            _row3 = New ChannelRow(_engine, 2, "CH3", 16, 356, Me, _monoFont)
            _row4 = New ChannelRow(_engine, 3, "CH4", 16, 494, Me, _monoFont)

            ' ---- master bus, line 1: effect toggles + volume + reset -------------------
            Dim mLabel As New Label()
            mLabel.Text = "MASTER"
            mLabel.Font = New Font(_monoFont.FontFamily, 12.0F, FontStyle.Bold)
            mLabel.ForeColor = Fg
            mLabel.BackColor = Color.Black
            mLabel.Location = New Point(16, 648)
            mLabel.AutoSize = True
            Me.Controls.Add(mLabel)

            _masterButtons = New Button(3) {}
            Dim mfx As String() = {"DISTORT", "LOW12", "LOW24", "HELL"}
            Dim mtags As String() = {"T", "L12", "L24", "H"}
            For i As Integer = 0 To 3
                Dim b As New Button()
                b.Text = mfx(i)
                b.Tag = mtags(i)
                b.Font = New Font(_monoFont.FontFamily, 8.0F, FontStyle.Bold)
                b.Size = New Size(64, 24)
                b.Location = New Point(120 + i * 76, 640)
                b.FlatStyle = FlatStyle.Flat
                b.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
                b.BackColor = Color.Black
                b.ForeColor = Fg
                AddHandler b.Click, AddressOf OnMasterClick
                Me.Controls.Add(b)
                If i < 3 Then
                    _masterButtons(i) = b
                Else
                    _btnMasterHell = b
                End If
            Next

            Dim volLbl As New Label()
            volLbl.Text = "VOL"
            volLbl.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            volLbl.ForeColor = Fg
            volLbl.BackColor = Color.Black
            volLbl.Location = New Point(500, 644)
            volLbl.AutoSize = True
            Me.Controls.Add(volLbl)

            _trackMasterVol = New GreenTrackBar()
            _trackMasterVol.Minimum = 0
            _trackMasterVol.Maximum = 12
            _trackMasterVol.Value = 0
            _trackMasterVol.SmallChange = 1
            _trackMasterVol.LargeChange = 3
            _trackMasterVol.TickFrequency = 3
            _trackMasterVol.Width = 96
            _trackMasterVol.Location = New Point(534, 640)
            Me.Controls.Add(_trackMasterVol)

            _labelMasterVol = New Label()
            _labelMasterVol.Text = "0dB"
            _labelMasterVol.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            _labelMasterVol.ForeColor = Fg
            _labelMasterVol.BackColor = Color.Black
            _labelMasterVol.Location = New Point(636, 644)
            _labelMasterVol.AutoSize = True
            Me.Controls.Add(_labelMasterVol)

            _btnReset = New Button()
            _btnReset.Text = "RESET"
            _btnReset.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            _btnReset.Size = New Size(68, 24)
            _btnReset.Location = New Point(690, 640)
            _btnReset.FlatStyle = FlatStyle.Flat
            _btnReset.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnReset.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            _btnReset.BackColor = Color.Black
            _btnReset.ForeColor = Fg
            Me.Controls.Add(_btnReset)

            ' master recorder (up to 60 s)
            _btnMasterRec = New Button()
            _btnMasterRec.Text = "REC MASTER"
            _btnMasterRec.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            _btnMasterRec.Size = New Size(110, 24)
            _btnMasterRec.Location = New Point(772, 640)
            _btnMasterRec.FlatStyle = FlatStyle.Flat
            _btnMasterRec.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnMasterRec.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            _btnMasterRec.BackColor = Color.Black
            _btnMasterRec.ForeColor = Fg
            Me.Controls.Add(_btnMasterRec)

            _lblMasterRec = New Label()
            _lblMasterRec.Text = "-"
            _lblMasterRec.Font = New Font(_monoFont.FontFamily, 8.5F)
            _lblMasterRec.ForeColor = DimFg
            _lblMasterRec.BackColor = Color.Black
            _lblMasterRec.Location = New Point(888, 644)
            _lblMasterRec.AutoSize = True
            Me.Controls.Add(_lblMasterRec)

            ' master highpass filters
            _btnMasterHigh12 = MakeMasterButton("HIGH12", "H12", 944, 640)
            _btnMasterHigh24 = MakeMasterButton("HIGH24", "H24", 1012, 640)
            Me.Controls.Add(_btnMasterHigh12)
            Me.Controls.Add(_btnMasterHigh24)

            ' ---- master bus, line 2: 3-band EQ + green-to-red meter --------------------
            Dim eqLbl As New Label()
            eqLbl.Text = "EQ"
            eqLbl.Font = New Font(_monoFont.FontFamily, 10.0F, FontStyle.Bold)
            eqLbl.ForeColor = Fg
            eqLbl.BackColor = Color.Black
            eqLbl.Location = New Point(16, 704)
            eqLbl.AutoSize = True
            Me.Controls.Add(eqLbl)

            _lblEq = New Label()
            _lblEq.Text = "L+0  M+0  H+0"
            _lblEq.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            _lblEq.ForeColor = Fg
            _lblEq.BackColor = Color.Black
            _lblEq.Location = New Point(52, 704)
            _lblEq.AutoSize = True
            Me.Controls.Add(_lblEq)

            MakeLabel2(150, 700, "LOWS")
            MakeLabel2(270, 700, "MIDS")
            MakeLabel2(390, 700, "HIGHS")
            _trackEqLow = MakeEqTrack(150, 716, 96)
            _trackEqMid = MakeEqTrack(270, 716, 96)
            _trackEqHigh = MakeEqTrack(390, 716, 96)
            Me.Controls.Add(_trackEqLow)
            Me.Controls.Add(_trackEqMid)
            Me.Controls.Add(_trackEqHigh)

            ' filter cut + green-to-red meter
            Dim cutLbl As New Label()
            cutLbl.Text = "CUT"
            cutLbl.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            cutLbl.ForeColor = Fg
            cutLbl.BackColor = Color.Black
            cutLbl.Location = New Point(500, 702)
            cutLbl.AutoSize = True
            Me.Controls.Add(cutLbl)

            _trackCut = New GreenTrackBar()
            _trackCut.Minimum = 0
            _trackCut.Maximum = 90
            _trackCut.Value = 39
            _trackCut.SmallChange = 1
            _trackCut.LargeChange = 9
            _trackCut.TickFrequency = 9
            _trackCut.Width = 92
            _trackCut.Location = New Point(528, 716)
            Me.Controls.Add(_trackCut)

            _lblCut = New Label()
            _lblCut.Text = "1000Hz"
            _lblCut.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            _lblCut.ForeColor = Fg
            _lblCut.BackColor = Color.Black
            _lblCut.Location = New Point(628, 702)
            _lblCut.AutoSize = True
            Me.Controls.Add(_lblCut)

            Dim levelLbl As New Label()
            levelLbl.Text = "LEVEL"
            levelLbl.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            levelLbl.ForeColor = Fg
            levelLbl.BackColor = Color.Black
            levelLbl.Location = New Point(668, 702)
            levelLbl.AutoSize = True
            Me.Controls.Add(levelLbl)

            _meter = New Panel()
            _meter.BackColor = Color.Black
            _meter.Size = New Size(200, 22)
            _meter.Location = New Point(716, 700)
            AddHandler _meter.Paint, AddressOf OnMeterPaint
            Me.Controls.Add(_meter)

            _lblDb = New Label()
            _lblDb.Font = New Font(_monoFont.FontFamily, 9.0F)
            _lblDb.ForeColor = Fg
            _lblDb.BackColor = Color.Black
            _lblDb.Location = New Point(924, 702)
            _lblDb.AutoSize = True
            Me.Controls.Add(_lblDb)

            Dim note As New Label()
            note.Text = "MIX BUS - effects shape the combined sound; the single mic feeds whichever channel is recording"
            note.Font = New Font(_monoFont.FontFamily, 8.0F)
            note.ForeColor = DimFg
            note.BackColor = Color.Black
            note.Location = New Point(16, 764)
            note.AutoSize = True
            Me.Controls.Add(note)

            ' ---- help line -----------------------------------------------------------------
            Dim help As New Label()
            help.Text = "ALIEN = record (1 s silent count-in)    STOP = store take (trims 0.25 s)    PLAY = loop    " &
                "ESC = stop all    RESET = defaults    takes auto-save to Loops\ch1..ch4.N.mp3"
            help.Font = New Font(_monoFont.FontFamily, 8.0F)
            help.ForeColor = DimFg
            help.BackColor = Color.Black
            help.Location = New Point(16, 788)
            help.AutoSize = True
            Me.Controls.Add(help)

            ' ---- FILES panel: saved takes, split into LOOPS and MASTERS --------------------
            Dim filesLbl As New Label()
            filesLbl.Text = "FILES"
            filesLbl.Font = New Font(_monoFont.FontFamily, 11.0F, FontStyle.Bold)
            filesLbl.ForeColor = Fg
            filesLbl.BackColor = Color.Black
            filesLbl.Location = New Point(1196, 84)
            filesLbl.AutoSize = True
            Me.Controls.Add(filesLbl)

            _lblFileCount = New Label()
            _lblFileCount.Text = "L0 M0"
            _lblFileCount.Font = New Font(_monoFont.FontFamily, 8.5F)
            _lblFileCount.ForeColor = DimFg
            _lblFileCount.BackColor = Color.Black
            _lblFileCount.Location = New Point(1276, 88)
            _lblFileCount.AutoSize = True
            Me.Controls.Add(_lblFileCount)

            Dim loopsLbl As New Label()
            loopsLbl.Text = "LOOPS"
            loopsLbl.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            loopsLbl.ForeColor = Fg
            loopsLbl.BackColor = Color.Black
            loopsLbl.Location = New Point(1196, 106)
            loopsLbl.AutoSize = True
            Me.Controls.Add(loopsLbl)

            _lstLoops = New ListBox()
            _lstLoops.BackColor = Color.Black
            _lstLoops.ForeColor = Fg
            _lstLoops.Font = New Font(_monoFont.FontFamily, 8.5F)
            _lstLoops.BorderStyle = BorderStyle.FixedSingle
            _lstLoops.IntegralHeight = False
            _lstLoops.SelectionMode = SelectionMode.One
            _lstLoops.Size = New Size(172, 132)
            _lstLoops.Location = New Point(1196, 122)
            Me.Controls.Add(_lstLoops)

            Dim mastersLbl As New Label()
            mastersLbl.Text = "MASTERS"
            mastersLbl.Font = New Font(_monoFont.FontFamily, 8.5F, FontStyle.Bold)
            mastersLbl.ForeColor = Fg
            mastersLbl.BackColor = Color.Black
            mastersLbl.Location = New Point(1196, 266)
            mastersLbl.AutoSize = True
            Me.Controls.Add(mastersLbl)

            _lstMasters = New ListBox()
            _lstMasters.BackColor = Color.Black
            _lstMasters.ForeColor = Fg
            _lstMasters.Font = New Font(_monoFont.FontFamily, 8.5F)
            _lstMasters.BorderStyle = BorderStyle.FixedSingle
            _lstMasters.IntegralHeight = False
            _lstMasters.SelectionMode = SelectionMode.One
            _lstMasters.Size = New Size(172, 132)
            _lstMasters.Location = New Point(1196, 282)
            Me.Controls.Add(_lstMasters)

            _btnFileDelete = New Button()
            _btnFileDelete.Text = "DEL L"
            _btnFileDelete.Font = New Font(_monoFont.FontFamily, 8.0F, FontStyle.Bold)
            _btnFileDelete.Size = New Size(82, 22)
            _btnFileDelete.Location = New Point(1196, 418)
            _btnFileDelete.FlatStyle = FlatStyle.Flat
            _btnFileDelete.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnFileDelete.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            _btnFileDelete.BackColor = Color.Black
            _btnFileDelete.ForeColor = Fg
            Me.Controls.Add(_btnFileDelete)

            _btnFileDeleteAll = New Button()
            _btnFileDeleteAll.Text = "DEL ALL L"
            _btnFileDeleteAll.Font = New Font(_monoFont.FontFamily, 8.0F, FontStyle.Bold)
            _btnFileDeleteAll.Size = New Size(82, 22)
            _btnFileDeleteAll.Location = New Point(1282, 418)
            _btnFileDeleteAll.FlatStyle = FlatStyle.Flat
            _btnFileDeleteAll.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnFileDeleteAll.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            _btnFileDeleteAll.BackColor = Color.Black
            _btnFileDeleteAll.ForeColor = Fg
            Me.Controls.Add(_btnFileDeleteAll)

            _btnMasterDelete = New Button()
            _btnMasterDelete.Text = "DEL M"
            _btnMasterDelete.Font = New Font(_monoFont.FontFamily, 8.0F, FontStyle.Bold)
            _btnMasterDelete.Size = New Size(82, 22)
            _btnMasterDelete.Location = New Point(1196, 444)
            _btnMasterDelete.FlatStyle = FlatStyle.Flat
            _btnMasterDelete.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnMasterDelete.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            _btnMasterDelete.BackColor = Color.Black
            _btnMasterDelete.ForeColor = Fg
            Me.Controls.Add(_btnMasterDelete)

            _btnMasterDeleteAll = New Button()
            _btnMasterDeleteAll.Text = "DEL ALL M"
            _btnMasterDeleteAll.Font = New Font(_monoFont.FontFamily, 8.0F, FontStyle.Bold)
            _btnMasterDeleteAll.Size = New Size(82, 22)
            _btnMasterDeleteAll.Location = New Point(1282, 444)
            _btnMasterDeleteAll.FlatStyle = FlatStyle.Flat
            _btnMasterDeleteAll.FlatAppearance.BorderColor = Color.FromArgb(70, 120, 70)
            _btnMasterDeleteAll.FlatAppearance.MouseOverBackColor = Color.FromArgb(15, 40, 15)
            _btnMasterDeleteAll.BackColor = Color.Black
            _btnMasterDeleteAll.ForeColor = Fg
            Me.Controls.Add(_btnMasterDeleteAll)

            ' ---- grid lines --------------------------------------------------------------
            AddHLine(216, 1186)
            AddHLine(354, 1186)
            AddHLine(492, 1186)
            AddHLine(636, 1186)
            Dim v As New Panel()
            v.BackColor = Grid
            v.Size = New Size(1, 880)
            v.Location = New Point(1186, 0)
            Me.Controls.Add(v)
        End Sub

        Private Sub AddHLine(ByVal y As Integer, ByVal w As Integer)
            Dim p As New Panel()
            p.BackColor = Grid
            p.Size = New Size(w, 1)
            p.Location = New Point(16, y)
            Me.Controls.Add(p)
        End Sub

        Private Sub MakeLabel2(ByVal x As Integer, ByVal y As Integer, ByVal txt As String)
            Dim l As New Label()
            l.Text = txt
            l.Font = New Font(_monoFont.FontFamily, 8.0F)
            l.ForeColor = DimFg
            l.BackColor = Color.Black
            l.Location = New Point(x, y)
            l.AutoSize = True
            Me.Controls.Add(l)
        End Sub' ============================================================================
        '  Behavior
        ' ============================================================================

        Private Sub OnMasterClick(ByVal sender As Object, ByVal e As EventArgs)
            Dim tag As String = CStr(CType(sender, Button).Tag)
            Select Case tag
                Case "T"
                    _engine.SetMasterDistortion(Not _engine.MasterDistort())
                Case "L12"
                    _engine.SetMasterLow12(Not _engine.MasterLow12())
                Case "L24"
                    _engine.SetMasterLow24(Not _engine.MasterLow24())
                Case "H"
                    _engine.SetMasterHell(Not _engine.MasterHell())
                Case "H12"
                    _engine.SetMasterHigh12(Not _engine.MasterHigh12())
                Case "H24"
                    _engine.SetMasterHigh24(Not _engine.MasterHigh24())
            End Select
        End Sub

        Private Sub OnCutScroll(ByVal sender As Object, ByVal e As EventArgs) Handles _trackCut.Scroll
            _engine.SetMasterCut(CutHzFromSlider(_trackCut.Value))
        End Sub

        ''' <summary>Slider 0..90 maps to 200..8000 Hz on a log curve.</summary>
        Private Shared Function CutHzFromSlider(ByVal v As Integer) As Single
            Dim t As Double = CDbl(v) / 90.0
            Return CSng(200.0 * Math.Pow(40.0, t))
        End Function

        Private Shared Function CutSliderFromHz(ByVal hz As Single) As Integer
            Dim t As Double = Math.Log(CDbl(hz) / 200.0) / Math.Log(40.0)
            If t < 0.0 Then t = 0.0
            If t > 1.0 Then t = 1.0
            Return CInt(Math.Round(t * 90.0))
        End Function

        Private Sub OnMasterVol(ByVal sender As Object, ByVal e As EventArgs) Handles _trackMasterVol.Scroll
            _engine.SetMasterVolume(CSng(-_trackMasterVol.Value))
        End Sub

        Private Sub OnEqScroll(ByVal sender As Object, ByVal e As EventArgs) Handles _trackEqLow.Scroll,
            _trackEqMid.Scroll, _trackEqHigh.Scroll
            _engine.SetMasterEq(CSng(_trackEqLow.Value - 12),
                                CSng(_trackEqMid.Value - 12),
                                CSng(_trackEqHigh.Value - 12))
        End Sub

        Private Sub OnResetClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnReset.Click
            _engine.ResetAll()
        End Sub

        Private Sub OnMasterRecClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnMasterRec.Click
            If _engine.MasterRecording() Then
                _engine.EndMasterRecord()
            Else
                _engine.BeginMasterRecord()
            End If
        End Sub

        ''' <summary>Thin terminal-green frame around the whole interface.</summary>
        Protected Overrides Sub OnPaint(ByVal e As PaintEventArgs)
            MyBase.OnPaint(e)
            Using pen As New Pen(Grid)
                e.Graphics.DrawRectangle(pen, 4, 4,
                                         Me.ClientSize.Width - 9, Me.ClientSize.Height - 9)
            End Using
        End Sub

        Private Sub OnCloseClick(ByVal sender As Object, ByVal e As EventArgs) Handles _btnClose.Click
            Me.Close()
        End Sub

        Private Sub OnInputChanged(ByVal sender As Object, ByVal e As EventArgs) Handles _cmbIn.SelectedIndexChanged
            If _cmbIn.SelectedIndex >= 0 Then
                _engine.SetInputDevice(_cmbIn.SelectedIndex)
                If _engine.HasInput Then
                    _lblMic.Text = "MIC   : " & _engine.InputDeviceName(_engine.CurrentInputDevice)
                End If
            End If
        End Sub

        ' ---- files ------------------------------------------------------------------

        Private Sub RefreshFiles()
            Try
                _fileList = ScanDir(LoopsDir(), _fileList, _lstLoops)
                _masterList = ScanDir(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mastersex"),
                                      _masterList, _lstMasters)
                _lblFileCount.Text = "L" & _fileList.Length.ToString() & " M" & _masterList.Length.ToString()
            Catch ex As Exception
            End Try
        End Sub

        Private Shared Function ScanDir(ByVal dir As String, ByVal oldList As String(),
                                        ByVal listBox As ListBox) As String()
            Dim names As New System.Collections.Generic.List(Of String)()
            If Directory.Exists(dir) Then
                For Each p As String In Directory.GetFiles(dir, "*.mp3")
                    names.Add(Path.GetFileName(p))
                Next
                For Each p As String In Directory.GetFiles(dir, "*.wav")
                    names.Add(Path.GetFileName(p))
                Next
                names.Sort()
            End If
            Dim arr As String() = names.ToArray()
            Dim same As Boolean = arr.Length = oldList.Length
            If same Then
                For i As Integer = 0 To arr.Length - 1
                    If arr(i) <> oldList(i) Then
                        same = False
                        Exit For
                    End If
                Next
            End If
            If Not same Then
                listBox.BeginUpdate()
                listBox.Items.Clear()
                For Each n As String In arr
                    listBox.Items.Add(n)
                Next
                listBox.EndUpdate()
            End If
            Return arr
        End Function

        Private Sub OnFileDelete(ByVal sender As Object, ByVal e As EventArgs) Handles _btnFileDelete.Click
            If _lstLoops.SelectedIndex < 0 Then Return
            Try
                File.Delete(Path.Combine(LoopsDir(), CStr(_lstLoops.SelectedItem)))
            Catch ex As Exception
            End Try
            RefreshFiles()
        End Sub

        Private Sub OnFileDeleteAll(ByVal sender As Object, ByVal e As EventArgs) Handles _btnFileDeleteAll.Click
            If _fileList.Length = 0 Then Return
            Dim answer As DialogResult = MessageBox.Show(
                "Delete all " & _fileList.Length.ToString() & " saved takes in Loops?",
                "LUPS - DELETE ALL LOOPS", MessageBoxButtons.YesNo, MessageBoxIcon.Warning)
            If answer <> DialogResult.Yes Then Return
            Try
                For Each n As String In _fileList
                    File.Delete(Path.Combine(LoopsDir(), n))
                Next
            Catch ex As Exception
            End Try
            RefreshFiles()
        End Sub

        Private Sub OnMasterDelete(ByVal sender As Object, ByVal e As EventArgs) Handles _btnMasterDelete.Click
            If _lstMasters.SelectedIndex < 0 Then Return
            Try
                File.Delete(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mastersex",
                                         CStr(_lstMasters.SelectedItem)))
            Catch ex As Exception
            End Try
            RefreshFiles()
        End Sub

        Private Sub OnMasterDeleteAll(ByVal sender As Object, ByVal e As EventArgs) Handles _btnMasterDeleteAll.Click
            If _masterList.Length = 0 Then Return
            Dim answer As DialogResult = MessageBox.Show(
                "Delete all " & _masterList.Length.ToString() & " master takes in mastersex?",
                "LUPS - DELETE ALL MASTERS", MessageBoxButtons.YesNo, MessageBoxIcon.Warning)
            If answer <> DialogResult.Yes Then Return
            Try
                For Each n As String In _masterList
                    File.Delete(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mastersex", n))
                Next
            Catch ex As Exception
            End Try
            RefreshFiles()
        End Sub

        ' ---- meter ----------------------------------------------------------------------

        ''' <summary>Green-to-red output meter: bar length follows the peak,
        ''' color sweeps green (quiet) through yellow to red (hot).</summary>
        Private Sub OnMeterPaint(ByVal sender As Object, ByVal e As PaintEventArgs)
            Dim g As Graphics = e.Graphics
            Dim w As Single = CSng(_meter.ClientSize.Width)
            Dim h As Single = CSng(_meter.ClientSize.Height)
            Dim peak As Single = _engine.OutPeak
            If peak < 0.0F Then peak = 0.0F
            If peak > 1.0F Then peak = 1.0F

            Dim fillW As Single = Math.Max(0.0F, Math.Min(w - 2.0F, (w - 2.0F) * peak))
            If fillW > 0.5F Then
                Using br As New LinearGradientBrush(New RectangleF(0, 0, w, h),
                                                    Color.FromArgb(40, 255, 40),
                                                    Color.FromArgb(255, 60, 40),
                                                    LinearGradientMode.Horizontal)
                    Dim cb As New ColorBlend(3)
                    cb.Colors = New Color() {Color.FromArgb(40, 255, 40),
                                             Color.FromArgb(255, 230, 60),
                                             Color.FromArgb(255, 60, 40)}
                    cb.Positions = New Single() {0.0F, 0.55F, 1.0F}
                    br.InterpolationColors = cb
                    g.FillRectangle(br, 1, 1, fillW, h - 2.0F)
                End Using
            End If
            Using pen As New Pen(Color.FromArgb(70, 120, 70))
                g.DrawRectangle(pen, 0, 0, w - 1, h - 1)
            End Using
        End Sub

        Protected Overrides Sub OnMouseDown(ByVal e As MouseEventArgs)
            If e.Button = MouseButtons.Left Then
                ReleaseCapture()
                SendMessage(Me.Handle, &HA1, 2, 0)
            End If
            MyBase.OnMouseDown(e)
        End Sub

        Protected Overrides Sub OnKeyDown(ByVal e As KeyEventArgs)
            Select Case e.KeyCode
                Case Keys.Escape
                    _engine.StopAll()
                    e.Handled = True
            End Select
            MyBase.OnKeyDown(e)
        End Sub

        Private Sub OnTimerTick(ByVal sender As Object, ByVal e As EventArgs) Handles _timer.Tick
            _row1.Refresh()
            _row2.Refresh()
            _row3.Refresh()
            _row4.Refresh()

            For i As Integer = 0 To _masterButtons.Length - 1
                Dim active As Boolean = False
                Select Case CStr(_masterButtons(i).Tag)
                    Case "T" : active = _engine.MasterDistort()
                    Case "L12" : active = _engine.MasterLow12()
                    Case "L24" : active = _engine.MasterLow24()
                End Select
                SetToggle(_masterButtons(i), active)
            Next
            SetToggle(_btnMasterHell, _engine.MasterHell())

            ' master recorder indicator
            If _engine.MasterRecording() Then
                _btnMasterRec.BackColor = Color.FromArgb(150, 0, 0)
                _btnMasterRec.ForeColor = Color.White
                _lblMasterRec.Text = _engine.MasterRecordSeconds().ToString("0.0") & "s/60s"
            Else
                _btnMasterRec.BackColor = Color.Black
                _btnMasterRec.ForeColor = Fg
                _lblMasterRec.Text = "-"
            End If
            _btnMasterRec.Invalidate()

            _labelMasterVol.Text = _engine.MasterVolumeDb().ToString("0") & "dB"
            Dim mv As Integer = CInt(-_engine.MasterVolumeDb())
            If _trackMasterVol.Value <> mv Then _trackMasterVol.Value = mv
            Dim e1 As Integer = CInt(Math.Max(0.0F, Math.Min(24.0F, _engine.MasterEqLow() + 12.0F)))
            Dim e2 As Integer = CInt(Math.Max(0.0F, Math.Min(24.0F, _engine.MasterEqMid() + 12.0F)))
            Dim e3 As Integer = CInt(Math.Max(0.0F, Math.Min(24.0F, _engine.MasterEqHigh() + 12.0F)))
            If _trackEqLow.Value <> e1 Then _trackEqLow.Value = e1
            If _trackEqMid.Value <> e2 Then _trackEqMid.Value = e2
            If _trackEqHigh.Value <> e3 Then _trackEqHigh.Value = e3
            _lblEq.Text = String.Format("L{0:+0;-0;0} M{1:+0;-0;0} H{2:+0;-0;0}",
                                        _engine.MasterEqLow(), _engine.MasterEqMid(), _engine.MasterEqHigh())
            SetToggle(_btnMasterHigh12, _engine.MasterHigh12())
            SetToggle(_btnMasterHigh24, _engine.MasterHigh24())
            Dim cutHz As Single = _engine.MasterCutHz()
            _lblCut.Text = CInt(Math.Round(CDbl(cutHz))).ToString() & "Hz"
            Dim cv As Integer = CutSliderFromHz(cutHz)
            If _trackCut.Value <> cv Then _trackCut.Value = cv

            _fileTick += 1
            If _fileTick >= 20 Then
                _fileTick = 0
                RefreshFiles()
            End If

            _meter.Invalidate()
            Dim peak As Single = _engine.OutPeak
            If peak < 0.000001F Then
                _lblDb.Text = "-inf dB"
            Else
                _lblDb.Text = (20.0 * Math.Log10(CDbl(peak))).ToString("+0.0;-0.0") & " dB"
            End If
        End Sub

        Protected Overrides Sub OnFormClosing(ByVal e As FormClosingEventArgs)
            _engine.Close()
            MyBase.OnFormClosing(e)
        End Sub

    End Class

End Namespace