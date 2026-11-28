' Reverse-Engineering DOS 1.0
' http://www.pagetable.com/?p=165
' IBMBIO: http://www.pagetable.com/?p=184

Public Class DiskImage
    Public Const EOF = -1
    Public Const EIO = -2

    Public Enum ImageStatus
        NoDisk
        DiskLoaded
        DiskImageNotFound
        UnsupportedImageFormat
    End Enum

    Public Enum DriveTypes
        Dt360k = 1
        Dt12M = 2
        Dt720K = 3
        Dt144M = 4
    End Enum

    Private geometryTable(,) As Integer = {
        {40, 1, 8, 160 * 1024},
        {40, 2, 8, 320 * 1024},
        {40, 1, 9, 180 * 1024},
        {40, 2, 9, 360 * 1024},
        {80, 2, 9, 720 * 1024},
        {80, 2, 15, 1200 * 1024},
        {80, 2, 18, 1440 * 1024},
        {80, 2, 36, 2880 * 1024}}

    Private file As IO.FileStream
    Protected Friend mCylinders As UInt16
    Protected Friend mHeads As UInt16
    Protected Friend mSectors As UInt16
    Protected Friend mSectorSize As UInt16
    Protected Friend mReadOnly As Boolean
    Protected Friend mStatus As ImageStatus = ImageStatus.NoDisk
    Protected Friend mFileLength As ULong

    Protected Shared Sub ReadExact(stream As IO.Stream, buffer() As Byte)
        Dim totalRead = 0

        While totalRead < buffer.Length
            Dim bytesRead = stream.Read(buffer, totalRead, buffer.Length - totalRead)
            If bytesRead = 0 Then Throw New IO.EndOfStreamException()
            totalRead += bytesRead
        End While
    End Sub
    Protected Friend mIsHardDisk As Boolean
    Protected Friend mFileName As String
    Protected Friend mDriveType As DriveTypes

    Protected Friend Shared mHardDiskCount As Integer

    Public Sub New()
    End Sub

    Public ReadOnly Property IsReadOnly As Boolean
        Get
            Return mReadOnly
        End Get
    End Property

    Public ReadOnly Property Status As ImageStatus
        Get
            Return mStatus
        End Get
    End Property

    Public ReadOnly Property IsHardDisk As Boolean
        Get
            Return mIsHardDisk
        End Get
    End Property

    Public ReadOnly Property FileName As String
        Get
            Return mFileName
        End Get
    End Property

    Public Shared ReadOnly Property HardDiskCount As Integer
        Get
            Return mHardDiskCount
        End Get
    End Property

    Public Sub New(fileName As String, Optional mountInReadOnlyMode As Boolean = False, Optional isHardDisk As Boolean = False)
        mFileName = X8086.FixPath(fileName)

        mCylinders = -1
        mHeads = -1
        mSectors = -1
        mFileLength = -1

        ' Images shipped with the emulator are kept pristine as "<name>-dist.<ext>": the first time "<name>.<ext>"
        ' is mounted it is created from that copy, so the emulator never writes to the distributed file (and
        ' deleting the working copy restores it)
        If Not IO.File.Exists(mFileName) Then
            Dim dist As String = IO.Path.Combine(IO.Path.GetDirectoryName(mFileName),
                                                 IO.Path.GetFileNameWithoutExtension(mFileName) + "-dist" + IO.Path.GetExtension(mFileName))
            If IO.File.Exists(dist) Then
                Try
                    IO.File.Copy(dist, mFileName)
                    X8086.Notify("DiskImage '{0}': created from '{1}'", X8086.NotificationReasons.Info, mFileName, IO.Path.GetFileName(dist))
                Catch ex As Exception
                    X8086.Notify("DiskImage '{0}': unable to create it from '{1}': {2}", X8086.NotificationReasons.Err, mFileName, dist, ex.Message)
                End Try
            End If
        End If

        If Not IO.File.Exists(mFileName) Then
            mStatus = ImageStatus.DiskImageNotFound
        Else
            OpenImage(mountInReadOnlyMode, isHardDisk)
        End If

        X8086.Notify("DiskImage '{0}': {1}", X8086.NotificationReasons.Info, mFileName, mStatus.ToString())
    End Sub

    Private Sub OpenImage(mountInReadOnlyMode As Boolean, isHardDisk As Boolean)
        mReadOnly = mountInReadOnlyMode

        Try
            If mReadOnly Then
                file = New IO.FileStream(mFileName, IO.FileMode.Open, IO.FileAccess.Read, IO.FileShare.ReadWrite)
            Else
                file = New IO.FileStream(mFileName, IO.FileMode.Open, IO.FileAccess.ReadWrite, IO.FileShare.ReadWrite)
            End If

            mFileLength = file.Length
            mIsHardDisk = isHardDisk

            If MatchGeometry() Then
                mStatus = ImageStatus.DiskLoaded
                If isHardDisk Then mHardDiskCount += 1
            Else
                mStatus = ImageStatus.UnsupportedImageFormat
            End If
        Catch ex As UnauthorizedAccessException
            If mountInReadOnlyMode Then
                mStatus = ImageStatus.UnsupportedImageFormat
            Else
                OpenImage(True, isHardDisk)
            End If
        Catch ex As Exception
            mStatus = ImageStatus.UnsupportedImageFormat
        End Try
    End Sub

    ' Guess the image's disk geometry based on its size
    Protected Friend Function MatchGeometry() As Boolean
        mSectorSize = 512

        If mIsHardDisk Then
            mStatus = ImageStatus.DiskLoaded

            If MatchGeometryMBR() Then Return True
            If MatchGeometryDOS() Then Return True

            Return False
        Else
            mCylinders = -1
            mHeads = -1
            mSectors = -1

            For i As Integer = 0 To geometryTable.Length / 4 - 1
                If mFileLength = geometryTable(i, 3) Then
                    mCylinders = geometryTable(i, 0)
                    mHeads = geometryTable(i, 1)
                    mSectors = geometryTable(i, 2)
                    Return True
                End If
            Next

            ' Cheap trick to handle images with garbage at the end of the image file (such as the copyright crap inserted by DiskImage)
            For i As Integer = 0 To geometryTable.Length / 4 - 1
                If Math.Abs(mFileLength - geometryTable(i, 3)) <= 512 Then
                    mCylinders = geometryTable(i, 0)
                    mHeads = geometryTable(i, 1)
                    mSectors = geometryTable(i, 2)
                    Return True
                End If
            Next

            Return False
        End If
    End Function

    Private Function MatchGeometryDOS() As Boolean
        Dim b(512 - 1) As Byte
        If Read(0, b) <> 0 Then Return False
        If b(510) <> &H55 OrElse b(511) <> &HAA Then Return False

        If (b(11 + 1) << 8) + b(11) <> mSectorSize Then Return False

        Dim h As Integer = (b(26 + 1) << 8) + b(26)
        Dim s As Integer = (b(24 + 1) << 8) + b(24)

        If h = 0 OrElse h > 255 Then Return False
        If s = 0 OrElse s > 255 Then Return False

        Dim c As Integer = mFileLength / (h * s * mSectorSize)

        mCylinders = c
        mSectors = s
        mHeads = h

        Return True
    End Function

    Private Function MatchGeometryMBR() As Boolean
        Dim b(512 - 1) As Byte
        If Read(0, b) <> 0 Then Return False
        If b(510) <> &H55 OrElse b(511) <> &HAA Then Return False

        Dim tc1 As Integer
        Dim th1 As Integer
        Dim ts1 As Integer

        Dim tc2 As Integer
        Dim th2 As Integer
        Dim ts2 As Integer

        Dim h As Integer = 0
        Dim s As Integer = 0

        Dim p As Integer
        For i As Integer = 0 To 4 - 1
            p = &H1BE + 16 * i

            If (b(p) And &H7F) <> 0 Then Return False

            ' Partition Start
            tc1 = b(p + 3) Or ((b(p + 2) And &HC0) << 2)
            th1 = b(p + 1)
            ts1 = b(p + 2) And &H3F
            h = If(th1 > h, th1, h)
            s = If(ts1 > s, ts1, s)

            ' Partition End
            tc2 = b(p + 7) Or ((b(p + 6) And &HC0) << 2)
            th2 = b(p + 5)
            ts2 = b(p + 6) And &H3F
            h = If(th2 > h, th2, h)
            s = If(ts2 > s, ts2, s)

            If tc2 < tc1 Then
                Return False
            ElseIf tc2 = tc1 Then
                If th2 < th1 Then
                    Return False
                ElseIf th2 = th1 Then
                    If ts2 < ts1 Then
                        Return False
                    End If
                End If
            End If
        Next

        If s = 0 Then Return False

        h += 1
        Dim c As Integer = mFileLength / (h * s * mSectorSize)

        mCylinders = c
        mSectors = s
        mHeads = h

        Return True
    End Function

    Public Function LBA(cylinder As UInt32, head As UInt32, sector As UInt32) As UInt32
        If mStatus <> ImageStatus.DiskLoaded Then Return -1

        cylinder = cylinder Or ((sector And &HC0) << 2)
        sector = sector And &H3F

        If cylinder >= mCylinders OrElse
            sector = 0 OrElse
            sector > mSectors OrElse
            head >= mHeads Then Return -1

        Return (((cylinder * mHeads) + head) * mSectors + sector - 1) * mSectorSize
    End Function

    Public Sub Close()
        Try
            If mStatus = ImageStatus.DiskLoaded Then
                If mIsHardDisk AndAlso mHardDiskCount > 0 Then mHardDiskCount -= 1 ' Mounted disks are what INT 13h reports
                file.Close()
            End If
        Catch
        Finally
            mStatus = ImageStatus.NoDisk
        End Try
    End Sub

    Public ReadOnly Property FileLength() As ULong
        Get
            Return mFileLength
        End Get
    End Property

    Public Overridable Function Read(offset As ULong, data() As Byte) As Integer
        If mStatus <> ImageStatus.DiskLoaded Then Return -1

        If offset < 0 OrElse offset + data.Length > mFileLength Then Return EOF

        Try
            file.Seek(offset, IO.SeekOrigin.Begin)
            ReadExact(file, data)
            Return 0
        Catch e As Exception
            Return EIO
        End Try
    End Function

    Public Overridable Function Write(offset As ULong, data() As Byte) As Integer
        If mStatus <> ImageStatus.DiskLoaded Then Return -1

        If offset < 0 OrElse offset + data.Length > mFileLength Then Return EOF

        Try
            file.Seek(offset, IO.SeekOrigin.Begin)
            file.Write(data, 0, data.Length)
            file.Flush() ' Hand every write to the OS right away: whatever the guest wrote must survive the emulator exiting
            Return 0
        Catch e As Exception
            Return EIO
        End Try
    End Function

    Public ReadOnly Property Tracks() As UInt16
        Get
            Return mCylinders
        End Get
    End Property

    Public ReadOnly Property Cylinders() As UInt16
        Get
            Return mCylinders
        End Get
    End Property

    Public ReadOnly Property Heads() As UInt16
        Get
            Return mHeads
        End Get
    End Property

    Public ReadOnly Property Sectors() As UInt16
        Get
            Return mSectors
        End Get
    End Property

    Public ReadOnly Property SectorSize As UInt16
        Get
            Return mSectorSize
        End Get
    End Property
End Class