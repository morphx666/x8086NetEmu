; SBTEST - Sound Blaster digital audio test for the 8086/8088 (DOS .COM program)
;
; Part of x8086NetEmu, MIT license.  Build: nasm -o sbtest.com sbtest.asm
;
; Checks the DSP, its interrupt, single-cycle DMA (command 14h) and auto-init DMA (command 1Ch) while playing
; sounds it generates itself, and checks with the BIOS clock that they last as long as they should. The card's
; settings come from the BLASTER variable (default: A220 I5 D1). Exit code: 0 = passed, 1 = failed, 2 = stopped.

        cpu     8086
        org     100h

RATE        equ 8000                    ; samples per second
TIMECONST   equ 256 - 1000000 / RATE
ONESHOT     equ 8000                    ; bytes in test 3 (1 second)
SHORTNOTE   equ 1960                    ; samples per note in test 3 (leaves room to end in silence)
HALF        equ 1024                    ; bytes per half of the auto-init buffer
NOTELEN     equ 1600                    ; samples per note in test 4 (0.2 seconds)
NOTES       equ 24
HALVES      equ NOTELEN * NOTES / HALF + 1 ; halves played in test 4 (38 = 4.9 seconds, ending in silence)
BUFSIZE     equ ONESHOT

start:
        cld
        mov     dx, msgTitle
        call    print
        call    parseBlaster
        call    showSettings
        jnc     .settingsOk
        mov     dx, msgBadSettings
        jmp     fail
.settingsOk:
        call    findBuffer

; ---- 1. DSP ----
        mov     dx, msgDsp
        call    print
        call    resetDsp
        jnc     .found
        mov     dx, msgNoDsp
        jmp     fail
.found:
        mov     al, 0E1h                ; get version
        call    writeDsp
        call    readDsp
        mov     [version+1], al
        call    readDsp
        mov     [version], al
        mov     dx, msgVersion
        call    print
        mov     al, [version+1]
        xor     ah, ah
        call    printNumber
        mov     al, '.'
        call    printChar
        mov     al, [version]
        aam
        push    ax
        mov     al, ah
        add     al, '0'
        call    printChar
        pop     ax
        add     al, '0'
        call    printChar
        call    printOk

; ---- 2. Interrupt ----
        mov     dx, msgIrq
        call    print
        call    hookIrq
        mov     word [irqCount], 0
        mov     al, 0F2h                ; ask the DSP for an interrupt
        call    writeDsp
        mov     cx, 9                   ; wait up to half a second
        mov     bx, 1
        call    waitIrqs
        jnc     .irqOk
        mov     dx, msgNoIrq
        jmp     failHooked
.irqOk:
        call    printOk

; ---- 3. Single-cycle DMA ----
        mov     dx, msgSingle
        call    print
        mov     word [notePtr], notesSingle
        mov     word [noteLeft], SHORTNOTE
        mov     word [noteLen], SHORTNOTE
        call    startSound
        mov     di, [buffer]
        mov     cx, ONESHOT
        call    generate
        mov     al, 0D1h                ; speaker on
        call    writeDsp
        call    setRate
        mov     al, 48h                 ; single-cycle DMA, memory to card
        mov     cx, ONESHOT
        call    programDma
        call    syncTick
        mov     word [irqCount], 0
        mov     al, 14h
        call    writeDsp
        mov     al, (ONESHOT - 1) & 0FFh
        call    writeDsp
        mov     al, (ONESHOT - 1) >> 8
        call    writeDsp
        mov     cx, 55                  ; 3 seconds
        mov     bx, 1
        call    waitIrqs
        jc      noEnd
        mov     bx, 18                  ; 1 second is 18.2 ticks
        call    checkTime
        jc      failTime

; ---- 4. Auto-init DMA ----
        cmp     byte [version+1], 2
        jae     .hasAutoInit
        mov     dx, msgOldDsp
        call    print
        jmp     passed
.hasAutoInit:
        mov     dx, msgAuto
        call    print
        mov     word [notePtr], notesAuto
        mov     word [noteLeft], NOTELEN
        mov     word [noteLen], NOTELEN
        call    startSound
        mov     di, [buffer]
        mov     cx, HALF * 2
        call    generate
        call    setRate
        mov     al, 58h                 ; auto-init DMA, memory to card
        mov     cx, HALF * 2
        call    programDma
        mov     al, 48h                 ; interrupt after every half
        call    writeDsp
        mov     al, (HALF - 1) & 0FFh
        call    writeDsp
        mov     al, (HALF - 1) >> 8
        call    writeDsp
        call    syncTick
        mov     word [irqCount], 0
        mov     al, 1Ch
        call    writeDsp
        xor     si, si                  ; halves played
.next:
        mov     cx, 18                  ; each half lasts 2.3 ticks
        mov     bx, si
        inc     bx
        call    waitIrqs
        jc      noEnd
        inc     si
        cmp     si, HALVES
        je      .played
        cmp     si, [irqCount]          ; did another half end before this one was refilled?
        je      .inTime
        mov     byte [late], 1
.inTime:
        mov     di, [buffer]            ; refill the half that was just played
        test    si, 1
        jnz     .fill
        add     di, HALF
.fill:
        mov     cx, HALF
        call    generate
        jmp     .next
.played:
        mov     bx, HALVES * HALF / 100 * 182 / (RATE / 10)
        call    checkTime
        pushf
        call    stopSound
        popf
        jc      failTime
        cmp     byte [late], 0
        je      passed
        mov     dx, msgLate
        call    print

passed:
        call    cleanUp
        mov     dx, msgPassed
        call    print
        mov     ax, 4C00h
        int     21h

noEnd:
        mov     dx, msgNoEnd
        cmp     byte [stopped], 0
        je      failHooked
        call    cleanUp
        mov     dx, msgStopped
        call    print
        mov     ax, 4C02h
        int     21h
failTime:
        mov     dx, msgTime
failHooked:
        push    dx
        call    cleanUp
        pop     dx
fail:
        push    dx
        mov     dx, msgFailed
        call    print
        pop     dx
        call    print
        mov     ax, 4C01h
        int     21h

; ------------------------------------------------------------------ Sound generator

; Writes CX samples at DI: two sine voices, a melody over a steady bass. The phases carry on from one call to the
; next, and after the last note the level glides to silence, so the sound has no clicks of its own: any click heard
; comes from the playback.
generate:
        push    si
        mov     si, [notePtr]
.sample:
        mov     bx, [si]
        or      bx, bx
        jz      .end
        add     bx, [phase1]
        mov     [phase1], bx
        mov     bl, bh
        xor     bh, bh
        mov     al, [sine+bx]
        mov     bx, [phase2]
        add     bx, [si+2]
        mov     [phase2], bx
        mov     bl, bh
        xor     bh, bh
        add     al, [sine+bx]
        add     al, 128
        stosb
        mov     [level], al
        dec     word [noteLeft]
        jnz     .same
        mov     ax, [noteLen]
        mov     [noteLeft], ax
        add     si, 4
.same:
        loop    .sample
.done:
        mov     [notePtr], si
        pop     si
        ret
.end:   mov     al, [level]
.glide: cmp     al, 128
        je      .store
        ja      .down
        inc     ax
        jmp     .store
.down:  dec     ax
.store: stosb
        loop    .glide
        mov     [level], al
        jmp     .done

; Starts both voices at the middle of the wave: silence
startSound:
        xor     ax, ax
        mov     [phase1], ax
        mov     [phase2], ax
        mov     byte [level], 128
        ret

; ------------------------------------------------------------------ DSP

; Carry set = no DSP
resetDsp:
        mov     dx, [port]
        add     dx, 6
        mov     al, 1
        out     dx, al
        mov     cx, 200                 ; at least 3 microseconds
.hold:  loop    .hold
        xor     al, al
        out     dx, al
        call    readDsp
        jc      .done
        cmp     al, 0AAh
        je      .done                   ; equal: carry is clear
        stc
.done:  ret

; Sends AL to the DSP
writeDsp:
        push    cx
        push    dx
        push    ax
        mov     dx, [port]
        add     dx, 0Ch
        xor     cx, cx
.wait:  in      al, dx
        test    al, 80h
        loopnz  .wait
        pop     ax
        out     dx, al
        pop     dx
        pop     cx
        ret

; Returns a byte from the DSP in AL; carry set = none came
readDsp:
        push    cx
        push    dx
        mov     dx, [port]
        add     dx, 0Eh
        xor     cx, cx
.wait:  in      al, dx
        test    al, 80h
        loopz   .wait
        jz      .none
        sub     dx, 4
        in      al, dx
        clc
        jmp     .done
.none:  stc
.done:  pop     dx
        pop     cx
        ret

setRate:
        mov     al, 40h
        call    writeDsp
        mov     al, TIMECONST
        jmp     writeDsp

stopSound:
        call    resetDsp                ; stops any transfer, even in the middle of a block
        mov     al, [dma]
        or      al, 4                   ; mask the DMA channel
        out     0Ah, al
        ret

; ------------------------------------------------------------------ DMA

; Finds room for the buffer inside one physical 64 KB page, which a DMA transfer can't cross
findBuffer:
        mov     ax, ds
        mov     cl, 4
        shl     ax, cl
        add     ax, bufferSpace         ; low 16 bits of the physical address
        mov     bx, bufferSpace
        mov     dx, ax
        add     dx, BUFSIZE - 1
        jnc     .fits
        sub     bx, ax                  ; move up to the start of the next page
.fits:  mov     [buffer], bx
        ret

; AL = mode (without the channel), CX = length: sets up the buffer's transfer
programDma:
        push    bx
        push    dx
        push    ax
        mov     al, [dma]
        or      al, 4
        out     0Ah, al                 ; mask the channel while changing it
        pop     ax
        or      al, [dma]
        out     0Bh, al
        out     0Ch, al                 ; low byte first
        mov     ax, ds                  ; physical address in BL:AX
        mov     bx, ax
        push    cx
        mov     cl, 4
        shl     ax, cl
        mov     cl, 12
        shr     bx, cl
        pop     cx
        add     ax, [buffer]
        adc     bl, 0
        mov     dl, [dma]
        xor     dh, dh
        shl     dl, 1                   ; address port
        out     dx, al
        mov     al, ah
        out     dx, al
        inc     dx                      ; count port
        dec     cx
        mov     al, cl
        out     dx, al
        mov     al, ch
        out     dx, al
        mov     al, bl
        mov     bl, [dma]
        xor     bh, bh
        mov     dl, [pagePorts+bx]
        out     dx, al
        mov     al, [dma]
        out     0Ah, al                 ; unmask
        pop     dx
        pop     bx
        ret

; ------------------------------------------------------------------ Interrupt and time

hookIrq:
        push    es
        mov     al, [irq]
        add     al, 8
        mov     [vector], al
        mov     ah, 35h
        int     21h
        mov     [oldIrq], bx
        mov     [oldIrq+2], es
        pop     es
        mov     dx, irqHandler
        mov     ah, 25h
        mov     al, [vector]
        int     21h
        mov     cl, [irq]
        mov     ah, 1
        shl     ah, cl
        not     ah
        cli
        in      al, 21h
        mov     [oldMask], al
        and     al, ah
        out     21h, al
        sti
        ret

; Silences the card and puts the interrupt back
cleanUp:
        call    stopSound
        mov     al, [oldMask]
        out     21h, al
        push    ds
        lds     dx, [oldIrq]
        mov     ah, 25h
        mov     al, [cs:vector]
        int     21h
        pop     ds
        ret

irqHandler:
        push    ax
        push    dx
        inc     word [cs:irqCount]
        mov     dx, [cs:port]
        add     dx, 0Eh
        in      al, dx                  ; tells the DSP that the interrupt was seen
        mov     al, 20h
        out     20h, al
        pop     dx
        pop     ax
        iret

; Returns the BIOS clock (18.2 ticks per second) in AX
getTicks:
        push    es
        xor     ax, ax
        mov     es, ax
        mov     ax, [es:46Ch]
        pop     es
        ret

; Waits for a clock tick and starts timing from it
syncTick:
        push    bx
        call    getTicks
        mov     bx, ax
.wait:  call    getTicks
        cmp     ax, bx
        je      .wait
        mov     [startTick], ax
        pop     bx
        ret

; Waits for BX interrupts in total, up to CX ticks. Carry set = they didn't come, or Esc was pressed
waitIrqs:
        push    dx
        call    getTicks
        mov     dx, ax
.wait:  cmp     [irqCount], bx
        jae     .done                   ; carry is clear
        mov     ah, 1
        int     16h
        jz      .noKey
        xor     ah, ah
        int     16h
        cmp     al, 27
        jne     .noKey
        mov     byte [stopped], 1
        stc
        jmp     .done
.noKey: call    getTicks
        sub     ax, dx
        cmp     ax, cx
        jb      .wait
        stc
.done:  pop     dx
        ret

; Shows the time since syncTick and compares it with BX ticks. Carry set = more than 2 ticks off
checkTime:
        call    getTicks
        sub     ax, [startTick]
        push    ax
        push    bx
        mov     bx, 100                 ; ticks * 100 / 182 = tenths of a second
        mul     bx
        add     ax, 9
        mov     bx, 182
        div     bx
        mov     bl, 10
        div     bl
        push    ax
        xor     ah, ah
        call    printNumber
        mov     al, '.'
        call    printChar
        pop     ax
        mov     al, ah
        add     al, '0'
        call    printChar
        mov     dx, msgSeconds
        call    print
        pop     bx
        pop     ax
        sub     ax, bx
        add     ax, 2
        cmp     ax, 4
        ja      .off
        call    printOk
        clc
        ret
.off:   stc
        ret

; ------------------------------------------------------------------ Settings

; Reads A (port, hexadecimal), I (interrupt) and D (DMA channel) from the BLASTER variable
parseBlaster:
        push    es
        mov     es, [2Ch]
        xor     di, di
.variable:
        cmp     byte [es:di], 0
        je      .done                   ; no such variable: keep the defaults
        mov     si, blasterName
        mov     cx, 8
        push    di
        repe    cmpsb
        pop     bx
        je      .values
        mov     di, bx
        xor     al, al
        mov     cx, -1
        repne   scasb
        jmp     .variable
.values:
        mov     al, [es:di]
        or      al, al
        jz      .done
        inc     di
        cmp     al, ' '
        jbe     .values
        and     al, 0DFh                ; upper case
        cmp     al, 'A'
        je      .port
        cmp     al, 'I'
        je      .irq
        cmp     al, 'D'
        je      .dma
.skip:  mov     al, [es:di]             ; skip the rest of an item this program doesn't use
        cmp     al, ' '
        jbe     .values
        inc     di
        jmp     .skip
.port:  call    parseHex
        mov     [port], dx
        jmp     .skip
.irq:   call    parseHex
        mov     [irq], dl
        jmp     .skip
.dma:   call    parseHex
        mov     [dma], dl
        jmp     .skip
.done:  pop     es
        ret

; Hexadecimal number at ES:DI to DX
parseHex:
        xor     dx, dx
.digit: mov     al, [es:di]
        cmp     al, '0'
        jb      .done
        cmp     al, '9'
        jbe     .decimal
        and     al, 0DFh
        cmp     al, 'A'
        jb      .done
        cmp     al, 'F'
        ja      .done
        sub     al, 7
.decimal:
        sub     al, '0'
        mov     cl, 4
        shl     dx, cl
        or      dl, al
        inc     di
        jmp     .digit
.done:  ret

; Carry set = settings this program can't use
showSettings:
        mov     dx, msgPort
        call    print
        mov     ax, [port]
        mov     cl, 8
        shr     ax, cl
        call    .hex
        mov     ax, [port]
        mov     cl, 4
        shr     ax, cl
        call    .hex
        mov     ax, [port]
        call    .hex
        mov     dx, msgIrqNumber
        call    print
        mov     al, [irq]
        xor     ah, ah
        call    printNumber
        mov     dx, msgDmaNumber
        call    print
        mov     al, [dma]
        xor     ah, ah
        call    printNumber
        mov     dx, msgNewLine
        call    print
        cmp     byte [irq], 2
        jb      .bad
        cmp     byte [irq], 7
        ja      .bad
        cmp     byte [dma], 3
        ja      .bad
        cmp     byte [dma], 2           ; the floppy drive's channel
        je      .bad
        clc
        ret
.bad:   stc
        ret
.hex:   and     al, 0Fh
        add     al, '0'
        cmp     al, '9'
        jbe     printChar
        add     al, 7
        jmp     printChar

; ------------------------------------------------------------------ Text

printOk:
        mov     dx, msgOk
print:
        push    ax
        mov     ah, 9
        int     21h
        pop     ax
        ret

printChar:
        push    dx
        mov     dl, al
        mov     ah, 2
        int     21h
        pop     dx
        ret

; Prints AX in decimal
printNumber:
        push    bx
        push    dx
        xor     dx, dx
        mov     bx, 10
        div     bx
        or      ax, ax
        jz      .last
        push    dx
        call    printNumber
        pop     dx
.last:  mov     al, dl
        add     al, '0'
        call    printChar
        pop     dx
        pop     bx
        ret

; ------------------------------------------------------------------ Data

msgTitle        db 'SBTEST: Sound Blaster digital audio test (Esc stops it)', 13, 10, '$'
msgPort         db 'Using port $'
msgIrqNumber    db 'h, interrupt $'
msgDmaNumber    db ', DMA channel $'
msgNewLine      db 13, 10, 13, 10, '$'
msgDsp          db '1. Sound Blaster chip (DSP)............. $'
msgVersion      db 'version $'
msgIrq          db '2. Interrupt............................ $'
msgSingle       db '3. Four rising notes (single-cycle DMA). $'
msgAuto         db '4. Melody with bass (auto-init DMA)..... $'
msgOldDsp       db '4. Skipped: auto-init DMA needs DSP version 2.00 or later', 13, 10, '$'
msgSeconds      db ' s$'
msgOk           db '  OK', 13, 10, '$'
msgPassed       db 13, 10, 'Passed. The notes should have sounded smooth, without clicks or gaps.', 13, 10, '$'
msgLate         db 13, 10, 'This computer was too slow to keep up in test 4, so gaps there are normal.', 13, 10, '$'
msgStopped      db 13, 10, 'Stopped.', 13, 10, '$'
msgFailed       db 13, 10, 'FAILED: $'
msgNoDsp        db 'no Sound Blaster answers at this port. Check the BLASTER variable.', 13, 10, '$'
msgNoIrq        db 'the interrupt did not arrive. Check I in the BLASTER variable.', 13, 10, '$'
msgNoEnd        db 'the sound never finished. Check D in the BLASTER variable.', 13, 10, '$'
msgTime         db 'the sound played at the wrong speed.', 13, 10, '$'
msgBadSettings  db 'this program supports interrupts 2 to 7 and DMA channels 0, 1 and 3.', 13, 10, '$'

blasterName     db 'BLASTER='
port            dw 220h
irq             db 5
dma             db 1
pagePorts       db 87h, 83h, 81h, 82h
late            db 0
stopped         db 0
phase1          dw 0
phase2          dw 0
level           db 128                  ; last sample generated

; Notes: phase steps (frequency * 65536 / RATE) of the melody and the bass, ending with 0
%define C3 1072
%define F3 1430
%define G3 1606
%define C4 2143
%define D4 2406
%define E4 2700
%define F4 2861
%define G4 3211
%define A4 3604
%define B4 4046
%define C5 4286
%define D5 4811

notesSingle     dw C4, C3, E4, C3, G4, C3, C5, C3, 0
notesAuto       dw C4, C3, E4, C3, G4, C3, C5, C3, G4, C3, E4, C3
                dw F4, F3, A4, F3, C5, F3, A4, F3, F4, F3, A4, F3
                dw G4, G3, B4, G3, D5, G3, B4, G3, G4, G3, D4, G3
                dw C4, C3, E4, C3, G4, C3, E4, C3, C4, C3, C4, C3, 0

; One period of a sine wave, amplitude 58
sine:
        db 0, 1, 3, 4, 6, 7, 9, 10, 11, 13, 14, 15, 17, 18, 20, 21
        db 22, 24, 25, 26, 27, 29, 30, 31, 32, 33, 35, 36, 37, 38, 39, 40
        db 41, 42, 43, 44, 45, 46, 47, 47, 48, 49, 50, 50, 51, 52, 52, 53
        db 54, 54, 55, 55, 56, 56, 56, 57, 57, 57, 57, 58, 58, 58, 58, 58
        db 58, 58, 58, 58, 58, 58, 57, 57, 57, 57, 56, 56, 56, 55, 55, 54
        db 54, 53, 52, 52, 51, 50, 50, 49, 48, 47, 47, 46, 45, 44, 43, 42
        db 41, 40, 39, 38, 37, 36, 35, 33, 32, 31, 30, 29, 27, 26, 25, 24
        db 22, 21, 20, 18, 17, 15, 14, 13, 11, 10, 9, 7, 6, 4, 3, 1
        db 0, -1, -3, -4, -6, -7, -9, -10, -11, -13, -14, -15, -17, -18, -20, -21
        db -22, -24, -25, -26, -27, -29, -30, -31, -32, -33, -35, -36, -37, -38, -39, -40
        db -41, -42, -43, -44, -45, -46, -47, -47, -48, -49, -50, -50, -51, -52, -52, -53
        db -54, -54, -55, -55, -56, -56, -56, -57, -57, -57, -57, -58, -58, -58, -58, -58
        db -58, -58, -58, -58, -58, -58, -57, -57, -57, -57, -56, -56, -56, -55, -55, -54
        db -54, -53, -52, -52, -51, -50, -50, -49, -48, -47, -47, -46, -45, -44, -43, -42
        db -41, -40, -39, -38, -37, -36, -35, -33, -32, -31, -30, -29, -27, -26, -25, -24
        db -22, -21, -20, -18, -17, -15, -14, -13, -11, -10, -9, -7, -6, -4, -3, -1

        section .bss
version         resw 1
irqCount        resw 1
startTick       resw 1
oldIrq          resw 2
vector          resb 1
oldMask         resb 1
notePtr         resw 1
noteLeft        resw 1
noteLen         resw 1
buffer          resw 1
bufferSpace     resb BUFSIZE * 2        ; twice the size, so that one half never crosses a 64 KB page
