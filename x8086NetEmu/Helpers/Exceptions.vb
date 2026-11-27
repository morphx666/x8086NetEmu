Partial Public Class X8086
    Public Class EmulatorErrorEventArgs
        Inherits EventArgs

        Public ReadOnly Property Message As String

        Public Sub New(msg As String)
            Message = msg
        End Sub
    End Class

    Private Sub OpCodeNotImplemented(Optional comment As String = "")
        Dim originalOpCodeSize As Integer = opCodeSize
        ThrowException(String.Format("OpCode '{0}' at {1} Not Implemented{2}", Decode(True).Mnemonic?.Replace("h:", ""),
                                                                               mRegisters.PointerAddressToString().Replace("h", ""),
                                                                               If(comment = "", "", ": " + comment)))
        opCodeSize = originalOpCodeSize
        If mV20 Then HandleInterrupt(6, False)
    End Sub

    Private Sub SystemHalted()
        mIsHalted = True
        ' With interrupts enabled HLT simply waits for the next interrupt (DOS idle loops do this constantly); only
        ' a HLT with interrupts disabled stops the machine for good
        If mFlags.IF = 0 Then ThrowException("System Halted")

        RaiseEvent EmulationHalted()

#If DEBUG Then
        RaiseEvent InstructionDecoded()
#End If
    End Sub

    Private Sub NoIOPort(port As Integer)
        Notify("No IO port response from {0} called at {1}:{2}", NotificationReasons.Warn,
        port.ToString("X4"),
                        mRegisters.CS.ToString("X4"),
                        mRegisters.IP.ToString("X4"))
    End Sub

    Public Sub RaiseException(message As String)
        ThrowException(message)
    End Sub

    Private Sub ThrowException(message As String)
        If mEnableExceptions Then
            Throw New Exception(message)
        Else
            Notify(message, NotificationReasons.Err)
            RaiseEvent Error(Me, New EmulatorErrorEventArgs(message))
        End If
    End Sub

    Public Enum NotificationReasons
        Info
        Warn
        Err
        Fck
        Dbg
    End Enum

    Public Shared Sub Notify(message As String, reason As NotificationReasons, ParamArray arg() As Object)
        Dim formattedMessage = reason.ToString().PadRight(4) + " " + String.Format(message, arg)

        If LogToConsole Then
            Console.WriteLine(formattedMessage)
#If DEBUG Then
            If reason = NotificationReasons.Dbg Then Debug.WriteLine(formattedMessage)
#End If
        End If

        RaiseEvent Output(message, reason, arg)
    End Sub
End Class
