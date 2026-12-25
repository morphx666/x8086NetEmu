Public Class PPI8255
    Inherits IOPortHandler

    Private sched As Scheduler
    Private irq As InterruptRequest
    Private timer As PIT8254

    Private ppiB As UInt32
    Private keyBuf As String
    Private lastKeyCode As UInt16 = 0
    Private keyShiftPending As Boolean

    Private keyMap As KeyMap
    Private keyUpStates(16 - 1) As Boolean

    Private cpu As X8086

    Private Class TaskSC
        Inherits Scheduler.SchTask

        Public Sub New(owner As IOPortHandler)
            MyBase.New(owner)
        End Sub

        Public Overrides Sub Run()
            Owner.Run()
        End Sub

        Public Overrides ReadOnly Property Name As String
            Get
                Return Owner.Name
            End Get
        End Property
    End Class
    Private sTask As New TaskSC(Me)

    ' Keyboard reset: holding the keyboard clock line low (port B bit 6) for over 12.5 ms makes the keyboard run its
    ' self test and answer AAh once the line is released and its data is accepted (bit 7 low). The BIOSes check it
    ' during the POST ("301" / "Keyboard Bad" when there is no answer).
    Private Class SelfTestTaskSC
        Inherits Scheduler.SchTask

        Private ReadOnly ppi As PPI8255

        Public Sub New(owner As PPI8255)
            MyBase.New(owner)
            ppi = owner
        End Sub

        Public Overrides Sub Run()
            ppi.SendSelfTestResult()
        End Sub

        Public Overrides ReadOnly Property Name As String
            Get
                Return "8255 Keyboard Self Test"
            End Get
        End Property
    End Class
    Private ReadOnly selfTestTask As New SelfTestTaskSC(Me)
    Private Const SELF_TEST_OK As UInt16 = &HAA
    Private clockLowTime As Long
    Private selfTestPending As Boolean
    Private selfTestShown As Boolean

    ' Set configuration switch data to be reported by PPI.
    ' bit 0: diskette drive present
    ' bit 1: math coprocessor present
    ' bits 3-2: memory size:
    '   00=256k, 01=512k, 10=576k, 11=640k
    ' bits 5-4: initial video mode:
    '   00=EGA/VGA, 01=CGA 40x25, 10=CGA 80x25 color, 11=MDA 80x25
    ' bits 7-6: one less than number of diskette drives (1 - 4 drives)
    Public Property SwitchData As Byte

    Public Sub New(cpu As X8086, irq As InterruptRequest)
        For i As UInt16 = &H60 To &H6F
            RegisteredPorts.Add(i)
        Next

        'PPISystemControl = x8086.WordToBitsArray(&HA5, PPISystemControl.Length)
        'PPI = x8086.WordToBitsArray(&HA, PPISystemControl.Length)
        'PPICommandModeRegister = &H99

        Me.cpu = cpu
        Me.sched = cpu.Sched
        Me.irq = irq
        If cpu.PIT IsNot Nothing Then
            timer = cpu.PIT
            timer.SetCh2Gate((ppiB And 1) <> 0)
        End If

        keyBuf = ""
        keyShiftPending = False
        keyMap = New KeyMap()
    End Sub

    Public Overrides ReadOnly Property Description As String
        Get
            Return "Programmable Peripheral Interface"
        End Get
    End Property

    Public Overrides ReadOnly Property Name As String
        Get
            Return "8255"
        End Get
    End Property

    Public Overrides Function [In](port As UInt16) As Byte
        Select Case port And 3
            Case 0 ' port &h60 (PPI port A)
                ' Return keyboard data if bit 7 in port B is cleared. While it is set, the 5150 returns its SW1 switches
                If (ppiB And &H80) = 0 Then
                    Dim data As Byte = GetKeyData()
                    ' With the clock held low and nothing received the data line reads high. The IBM PC BIOS takes a
                    ' zero here as the jumper that selects the factory test mode
                    Return If(data = 0 AndAlso (ppiB And &H40) = 0, &HFF, data)
                End If
                Return If(cpu.Model = X8086.Models.IBMPC_5150, SwitchData, 0)
            Case 1 ' port &h61 (PPI port B)
                ' Return last value written to the port.
                Return ppiB
            Case 2 ' port &h62 (PPI port C)
                Return GetStatusByte()
            Case Else
                ' Reading from port &h63 is not supported
                Return &HFF
        End Select
    End Function

    Public Overrides Sub Out(port As UInt16, value As Byte)
        Select Case port And 3
            Case 1
                ' Write to port 0x61 (system control port)
                ' bit 0: gate signal for timer channel 2
                ' bit 1: speaker control: 0=disconnect, 1=connect to timer 2
                ' bit 3: read low(0) or high(1) nibble of S2 switches
                ' bit 4: NMI RAM parity check disable
                ' bit 5: NMI I/O check disable
                ' bit 6: enable(1) or disable(0) keyboard clock ??
                ' bit 7: pulse 1 to reset keyboard and IRQ1
                Dim oldValue As UInt32 = ppiB
                ppiB = value
                UpdateKeyboardReset(oldValue)
                If (timer IsNot Nothing) AndAlso ((oldValue Xor value) And 1) <> 0 Then
                    timer.SetCh2Gate((ppiB And 1) <> 0)
                    If timer.Speaker IsNot Nothing Then timer.Speaker.Enabled = (value And 1) = 1
                End If

        End Select
    End Sub

    Private Sub UpdateKeyboardReset(oldValue As UInt32)
        If (oldValue And &H40) <> 0 AndAlso (ppiB And &H40) = 0 Then
            clockLowTime = sched.CurrentTime
        ElseIf (oldValue And &H40) = 0 AndAlso (ppiB And &H40) <> 0 Then
            ' The BIOSes time this with a delay loop, so the threshold follows the CPU clock
            If sched.CurrentTime - clockLowTime > Scheduler.HOSTCLOCK / 80 * X8086.BASECLOCK / cpu.Clock Then selfTestPending = True
        End If

        If (ppiB And &H80) <> 0 AndAlso selfTestShown Then
            ' The result was acknowledged: the keyboard interface's shift register is empty again
            selfTestShown = False
            lastKeyCode = 0
        End If

        If selfTestPending AndAlso (ppiB And &HC0) = &H40 Then
            selfTestPending = False
            selfTestTask.Cancel()
            sched.RunTaskAfter(selfTestTask, Scheduler.HOSTCLOCK \ 2000)
        End If
    End Sub

    Private Sub SendSelfTestResult()
        SyncLock keyBuf
            If keyBuf.Length > 0 Then Exit Sub ' The user is already typing
            lastKeyCode = SELF_TEST_OK
            selfTestShown = True
        End SyncLock
        irq?.Raise(True)
    End Sub

    Public Overrides Sub Run()
        keyShiftPending = False
        TrimBuffer()
        If keyBuf.Length() > 0 AndAlso irq IsNot Nothing Then irq.Raise(True)
    End Sub

    Private Sub TrimBuffer()
        SyncLock keyBuf
            keyBuf = keyBuf.Substring(1)
            Array.Copy(keyUpStates, 1, keyUpStates, 0, keyUpStates.Length - 1)
        End SyncLock
    End Sub

    ' Scancode bytes waiting to be read by the keyboard interrupt handler
    Public ReadOnly Property PendingKeyData As Integer
        Get
            Return keyBuf.Length
        End Get
    End Property

    ' Store a scancode byte in the buffer
    Public Sub PutKeyData(v As Integer, isKeyUp As Boolean)
        If keyBuf.Length = 16 Then TrimBuffer()

        SyncLock keyBuf
            keyBuf += Convert.ToChar(v)
            keyUpStates(keyBuf.Length - 1) = isKeyUp

            If keyBuf.Length = 1 AndAlso irq IsNot Nothing Then irq.Raise(True)
        End SyncLock
    End Sub

    Public Function Reset() As Boolean
        Dim r As Boolean

        SyncLock keyBuf
            If keyBuf.Length = 0 Then
                r = False
            Else
                keyBuf = ""
                lastKeyCode = -1
                keyShiftPending = False

                For i As Integer = 0 To keyUpStates.Length - 1
                    keyUpStates(i) = False
                Next

                r = True
            End If
        End SyncLock

        Return r
    End Function

    ' Get a scancode byte from the buffer
    Public Function GetKeyData() As UInt16
        ' release interrupt
        If irq IsNot Nothing Then irq.Raise(False)
        ' if the buffer is empty, we just return the most recent byte 

        SyncLock keyBuf
            If keyBuf.Length() > 0 Then
                ' read byte from buffer
                selfTestShown = False
                lastKeyCode = keyMap.GetScanCode(AscW(keyBuf(0))) And &HFF
                If keyUpStates(0) Then lastKeyCode = lastKeyCode Or &H80

                ' wait .5 msec before going to the next byte (scheduler time is in host clock ticks)
                If Not keyShiftPending Then
                    keyShiftPending = True
                    sched.RunTaskAfter(sTask, Scheduler.HOSTCLOCK \ 2000)
                End If
            End If
        End SyncLock

        ' return scancode byte
        Return lastKeyCode
    End Function

    ' Get status byte for Port C read.
    ' bits 3-0: low/high nibble of S2 byte depending on bit 3 of port B
    ' bit 4: inverted speaker signal
    ' bit 5: timer 2 output status
    ' bit 6: I/O channel parity error occurred (we always set it to 0)
    ' bit 7: RAM parity error occurred (we always set it to 0)
    Private Function GetStatusByte() As Byte
        Dim timerout As Boolean = If(timer Is Nothing, 0, timer.GetOutput(2))
        Dim speakerout As Boolean = timerout AndAlso ((ppiB And 2) <> 0)
        Dim vh As Integer = If(speakerout, 0, &H10) Or If(timerout, &H20, 0)
        ' On the 5150 bit 4 is the cassette input, which follows timer 2 while the cassette motor is off
        If cpu.Model = X8086.Models.IBMPC_5150 Then vh = If(timerout, &H30, 0)
        Dim vl As Integer
        If cpu.Model = X8086.Models.IBMPC_5150 Then
            ' SW2: memory above the first 64 KB, in 32 KB units. Bit 2 of port B selects switches 1-4 (set) or 5 (cleared)
            Dim sw2 As Integer = Math.Max(0, cpu.MemorySizeKB - 64) \ 32
            vl = If((ppiB And &H4) <> 0, sw2, sw2 >> 4)
        Else
            vl = If((ppiB And &H8) = 0, SwitchData, SwitchData >> 4)
        End If
        Return (vh And &HF0) Or (vl And &HF)
    End Function
End Class
