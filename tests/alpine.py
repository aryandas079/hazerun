"""Boot the official Alpine virt ISO twice and verify a guest-written disk marker."""
import hashlib, json, os, pathlib, shutil, socket, subprocess, sys, tempfile, time, urllib.request

lab = pathlib.Path("out/lab").resolve()
lab.mkdir(parents=True, exist_ok=True)
qemu = pathlib.Path(sys.argv[1]).resolve() if len(sys.argv)>1 else lab / "qemu"
run = pathlib.Path(tempfile.mkdtemp(dir=lab))
iso = lab / "alpine.iso"
if not iso.exists():
    urllib.request.urlretrieve("https://dl-cdn.alpinelinux.org/alpine/v3.25/releases/x86_64/alpine-virt-3.25.1-x86_64.iso",iso)
if hashlib.sha256(iso.read_bytes()).hexdigest() != "898a1dbca84095f8d154feb34c190d2e7d0c158057bf4013b41b666212d57352":
    raise ValueError("Incorrect Alpine ISO")
seven = shutil.which("7z") or r"C:\Program Files\7-Zip\7z.exe"
subprocess.run([seven,"x",str(iso), "boot/vmlinuz-virt","boot/initramfs-virt"],cwd=run,check=True)
subprocess.run([qemu/"qemu-img.exe","create","-f","qcow2","guest.qcow2","2G"],cwd=run,check=True)
print(run, flush=True)
install = os.getenv("HAZERUN_INSTALL_TEST") == "1"

def boot(index):
    server = socket.socket()
    server.bind(("127.0.0.1",0))
    server.listen(1)
    server.settimeout(40)
    args=[qemu/"qemu-system-x86_64.exe","-machine","pc","-accel",os.getenv("HAZERUN_ACCEL","tcg"),
          "-cpu","qemu64" if os.getenv("HAZERUN_ACCEL")=="whpx" else "max","-m","768","-smp","2","-display","none","-nic","none","-qmp","stdio",
          "-monitor","none","-kernel","boot/vmlinuz-virt","-initrd","boot/initramfs-virt",
          "-append","console=ttyS0 modules=loop,squashfs,sd-mod,sr-mod",
          "-serial",f"tcp:127.0.0.1:{server.getsockname()[1]}","-cdrom",iso,
          "-drive","file=guest.qcow2,format=qcow2,if=ide","-no-reboot"]
    if install and index==1:
        args[args.index("-nic")+1]="user,model=virtio-net-pci"
    if index==3 or (install and index==2):
        del args[args.index("-kernel"):args.index("-serial")]
        del args[args.index("-cdrom"):args.index("-drive")]
    p=subprocess.Popen(args,cwd=run,stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)
    def qmp(name):
        p.stdin.write(json.dumps({"execute":name})+"\n")
        p.stdin.flush()
        while True:
            msg=json.loads(p.stdout.readline())
            if 'return' in msg: return msg['return']
            if 'error' in msg: raise RuntimeError(msg)
    try:
        serial,_=server.accept()
        server.close()
        serial.settimeout(100)
        assert 'QMP' in json.loads(p.stdout.readline())
        qmp('qmp_capabilities')
        log=open(run/f'boot-{index}.log','wb')
        def wait(pattern):
            data=b''
            start=time.monotonic()
            while pattern not in data:
                b=serial.recv(4096)
                if not b or time.monotonic()-start>240: raise RuntimeError(data[-500:])
                log.write(b)
                log.flush()
                data=(data+b)[-65536:]
            print(data[-120:].decode(errors="replace"),flush=True)
        if index==3 and not install:
            wait(b'boot:')
            serial.sendall(b'virt console=ttyS0\r')
        wait(b'login:')
        qmp('stop')
        assert qmp('query-status')['status']=='paused'
        qmp('cont')
        assert qmp('query-status')['running']
        print('QMP pause and resume passed',flush=True)
        serial.sendall(b'root\r')
        wait(b'# ')
        if install and index==1:
            # Only the newly created test disk and read-only Alpine image are attached.
            serial.sendall(b"ip link set eth0 up && udhcpc -n -q -i eth0; echo https://dl-cdn.alpinelinux.org/alpine/v3.25/main >> /etc/apk/repositories\r")
            wait(b'# ')
            serial.sendall(b"ERASE_DISKS=/dev/sda KERNELOPTS='console=ttyS0' setup-disk -m sys -s 0 /dev/sda && echo installed-$(uname -s)\r")
            wait(b'installed-Linux')
        elif install:
            assert len([b for b in qmp('query-block') if 'inserted' in b])==1
            if index==2:
                serial.sendall(b"echo HazeRun-installed > /root/test-marker && sync && echo wrote-$(uname -s)\r")
                wait(b'wrote-Linux')
            serial.sendall(b"cat /root/test-marker; mount | grep ' on / '\r")
            wait(b'HazeRun-installed')
        elif index==1:
            serial.sendall(b"echo HazeRun-guest > /dev/sda && sync && echo write-$(uname -s)\r")
            wait(b'write-Linux')
        if index<=2 and not install:
            serial.sendall(b"head -c 13 /dev/sda; echo\r")
            wait(b'HazeRun-guest')
        if index==2 and not install:
            # Prepare this test disk with the hybrid Linux boot image.
            serial.sendall(b"dd if=/dev/sr0 of=/dev/sda bs=1M && sync && echo copied-$(uname -s)\r")
            wait(b'copied-Linux')
        if index==3 and not install:
            inserted=[v['inserted'] for v in qmp('query-block') if 'inserted' in v]
            assert len(inserted)==1 and inserted[0]['drv']=='qcow2',inserted
            serial.sendall(b"echo disk-$(uname -s)\r")
            wait(b'disk-Linux')
        serial.sendall(b"poweroff\r")
        if p.wait(timeout=60)!=0: raise RuntimeError("Unclean shutdown")
        print("Guest shutdown completed",flush=True)
    finally:
        server.close()
        if p.poll() is None: p.kill()
        p.wait()

boot(1)
boot(2)
print("PASS: Alpine guest output and QCOW2 persistence")
boot(3)
print("PASS: BIOS boot from prepared QCOW2 with no ISO or direct kernel")
