package main

import (
	"syscall"
	"unsafe"
)

var (
	modkernel32              = syscall.NewLazyDLL("kernel32.dll")
	modpsapi                 = syscall.NewLazyDLL("psapi.dll")
	procOpenProcess          = modkernel32.NewProc("OpenProcess")
	procCloseHandle          = modkernel32.NewProc("CloseHandle")
	procGetProcessTimes      = modkernel32.NewProc("GetProcessTimes")
	procGetProcessMemoryInfo = modpsapi.NewProc("GetProcessMemoryInfo")
)

const processQueryLimitedInformation = 0x1000

type winFiletime struct{ LowDateTime, HighDateTime uint32 }

func (f winFiletime) seconds() float64 {
	nsec := int64(f.HighDateTime)<<32 | int64(f.LowDateTime)
	return float64(nsec) / 1e7
}

func openForQuery(pid int) uintptr {
	h, _, _ := procOpenProcess.Call(processQueryLimitedInformation, 0, uintptr(pid))
	return h
}

func cpuWindows(pid int) float64 {
	h := openForQuery(pid)
	if h == 0 {
		return -1
	}
	defer procCloseHandle.Call(h)
	var creation, exit, kernel, user winFiletime
	r, _, _ := procGetProcessTimes.Call(h,
		uintptr(unsafe.Pointer(&creation)), uintptr(unsafe.Pointer(&exit)),
		uintptr(unsafe.Pointer(&kernel)), uintptr(unsafe.Pointer(&user)))
	if r == 0 {
		return -1
	}
	return kernel.seconds() + user.seconds()
}

type memCounters struct {
	cb                         uint32
	PageFaultCount             uint32
	PeakWorkingSetSize         uintptr
	WorkingSetSize             uintptr
	QuotaPeakPagedPoolUsage    uintptr
	QuotaPagedPoolUsage        uintptr
	QuotaPeakNonPagedPoolUsage uintptr
	QuotaNonPagedPoolUsage     uintptr
	PagefileUsage              uintptr
	PeakPagefileUsage          uintptr
}

func rssWindows(pid int) int64 {
	h := openForQuery(pid)
	if h == 0 {
		return 0
	}
	defer procCloseHandle.Call(h)
	var mc memCounters
	mc.cb = uint32(unsafe.Sizeof(mc))
	r, _, _ := procGetProcessMemoryInfo.Call(h, uintptr(unsafe.Pointer(&mc)), uintptr(mc.cb))
	if r == 0 {
		return 0
	}
	return int64(mc.WorkingSetSize) / 1024
}
