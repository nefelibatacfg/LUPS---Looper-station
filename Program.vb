Option Strict On
Option Explicit On

Imports System
Imports System.Threading
Imports System.Windows.Forms

Namespace Looper

    Friend Module Program

        <STAThread()>
        Public Sub Main(ByVal args As String())
            Dim mode As String = ""
            If args.Length > 0 Then mode = args(0).ToLowerInvariant()
            Select Case mode
                Case "/selftest"
                    Dim ok As Boolean = SelfTest.Run()
                    Environment.Exit(If(ok, 0, 1))
                    Return
                Case "/autotest"
                    AddHandler AppDomain.CurrentDomain.UnhandledException,
                        Sub(s As Object, e As UnhandledExceptionEventArgs)
                            Try
                                Dim crash As String = "CRASH " & DateTime.Now.ToString("HH:mm:ss") & vbCrLf &
                                    e.ExceptionObject.ToString()
                                System.IO.File.WriteAllText(System.IO.Path.Combine(
                                    AppDomain.CurrentDomain.BaseDirectory, "autotest.txt"), crash)
                            Catch
                            End Try
                            ' keep the process alive so a REPL can see the report - no: exit
                            Environment.Exit(77)
                        End Sub
                    Dim ok As Boolean = AutoTest.Run()
                    Environment.Exit(If(ok, 0, 1))
                    Return
            End Select
            Application.EnableVisualStyles()
            Application.SetCompatibleTextRenderingDefault(True)
            AddHandler Application.ThreadException,
                Sub(s As Object, e As ThreadExceptionEventArgs)
                    Try
                        System.IO.File.WriteAllText(System.IO.Path.Combine(
                            AppDomain.CurrentDomain.BaseDirectory, "ui_crash.txt"),
                            e.Exception.ToString())
                    Catch
                    End Try
                End Sub
            Application.Run(New StationForm())
        End Sub

    End Module

End Namespace