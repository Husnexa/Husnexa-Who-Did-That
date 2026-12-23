# hidden.py <desktop> <seconds> <command line>: runs a program on a desktop of its own that nobody sees
import ctypes as c,sys
from ctypes import wintypes as w
class SI(c.Structure): _fields_=[('cb',w.DWORD),('r',w.LPWSTR),('desk',w.LPWSTR),('title',w.LPWSTR)]+[(n,w.DWORD) for n in 'x y xs ys xc yc fa fl'.split()]+[('sw',w.WORD),('cb2',w.WORD),('r2',c.c_void_p),('i',w.HANDLE),('o',w.HANDLE),('e',w.HANDLE)]
class PI(c.Structure): _fields_=[('p',w.HANDLE),('t',w.HANDLE),('pid',w.DWORD),('tid',w.DWORD)]
u=c.WinDLL('user32',use_last_error=True); k=c.WinDLL('kernel32',use_last_error=True); u.CreateDesktopW.restype=w.HANDLE
assert u.CreateDesktopW(sys.argv[1],None,None,0,0x10000000,None)
s=SI(); s.cb=c.sizeof(s); s.desk='WinSta0\\'+sys.argv[1]; p=PI()
assert k.CreateProcessW(None,c.create_unicode_buffer(sys.argv[3]),None,None,False,0x08000000,None,None,c.byref(s),c.byref(p)),c.get_last_error()
if k.WaitForSingleObject(w.HANDLE(p.p),int(sys.argv[2])*1000): print('TIME IS UP'); k.TerminateProcess(w.HANDLE(p.p),1)
