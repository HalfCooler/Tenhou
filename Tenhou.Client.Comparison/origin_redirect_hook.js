'use strict';

// Frida hook for Tenhou.Client.Origin (Windows 130/0005, x86, SHA-256 96164cdb...):
// 1. Redirects official game server lookups & TCP connections (b.tenhou.net:10080)
//    to the local synchronized loopback replay server (127.0.0.1:<targetPort>).
// 2. In passive synchronized replay (no human clicks), clears Origin's pending
//    interactive state (my_turn, action mask, action buttons via FUN_00485fe0, and
//    countdown clock 0xfb8 via WM_CLOSE) right before FUN_00489c40 processes the
//    next turn-advancing S->C frame, preventing phantom timeout auto-discards and
//    stuck action buttons.

let targetPort = 10080;
let targetHost = '127.0.0.1';
const loopbackStr = Memory.allocAnsiString('127.0.0.1');
const hookedAddresses = new Set();
let passiveCleanupInstalled = false;

function htons(port) {
    return ((port & 0xff) << 8) | ((port >> 8) & 0xff);
}

function ntohs(netPort) {
    return ((netPort & 0xff) << 8) | ((netPort >> 8) & 0xff);
}

function ipv4ToUint32LE(ip) {
    const parts = ip.split('.').map(v => parseInt(v, 10) & 0xff);
    return ((parts[3] << 24) | (parts[2] << 16) | (parts[1] << 8) | parts[0]) >>> 0;
}

function findExport(moduleName, exportName) {
    const mod = Process.findModuleByName(moduleName);
    if (!mod) return null;
    return mod.findExportByName(exportName);
}

function installDnsHook(moduleName) {
    const addr = findExport(moduleName, 'WSAAsyncGetHostByName');
    if (!addr || hookedAddresses.has(addr.toString())) return;
    hookedAddresses.add(addr.toString());
    Interceptor.attach(addr, {
        onEnter(args) {
            // HANDLE WSAAsyncGetHostByName(HWND hWnd, u_int wMsg, const char *name, char *buf, int buflen)
            const namePtr = args[2];
            if (namePtr.isNull()) return;
            const host = namePtr.readCString();
            if (host && host.toLowerCase().indexOf('tenhou.net') !== -1) {
                args[2] = loopbackStr;
                send({ kind: 'dns_redirect', from: host, to: targetHost });
            }
        },
    });
}

function installConnectHook(moduleName) {
    const addr = findExport(moduleName, 'connect');
    if (!addr || hookedAddresses.has(addr.toString())) return;
    hookedAddresses.add(addr.toString());
    Interceptor.attach(addr, {
        onEnter(args) {
            // int connect(SOCKET s, const struct sockaddr *name, int namelen)
            const sockaddr = args[1];
            const namelen = args[2].toInt32();
            if (sockaddr.isNull() || namelen < 16) return;
            const family = sockaddr.readU16();
            if (family !== 2) return; // AF_INET
            const port = ntohs(sockaddr.add(2).readU16());
            if (port !== 10080) return;
            const origIp = [
                sockaddr.add(4).readU8(),
                sockaddr.add(5).readU8(),
                sockaddr.add(6).readU8(),
                sockaddr.add(7).readU8(),
            ].join('.');
            sockaddr.add(2).writeU16(htons(targetPort));
            sockaddr.add(4).writeU32(ipv4ToUint32LE(targetHost));
            send({
                kind: 'connect_redirect',
                from: `${origIp}:${port}`,
                to: `${targetHost}:${targetPort}`,
            });
        },
    });
}

function shouldClearInteractiveState(xml) {
    if (!xml || xml.charCodeAt(0) !== 60 /* '<' */) return false;
    const ch = xml.charAt(1);
    // Self-discard (<d33/>), opponent/self draws (<T/U/V/W), calls (<N .../>),
    // and round boundary frames (<INIT>, <REINIT>, <AGARI>, <RYUUKYOKU>) all advance
    // past any previous pending turn/call prompt.
    if (ch === 'd' && xml.length >= 3 && xml.charCodeAt(2) >= 48 && xml.charCodeAt(2) <= 57) return true;
    if (ch === 'T' || ch === 'U' || ch === 'V' || ch === 'W' || ch === 'N') return true;
    return (
        xml.startsWith('<INIT') ||
        xml.startsWith('<REINIT') ||
        xml.startsWith('<AGARI') ||
        xml.startsWith('<RYUUKYOKU')
    );
}

function installPassiveCleanupHook() {
    if (passiveCleanupInstalled) return;
    const mainMod = Process.mainModule;
    if (!mainMod) return;

    // Verified static function entry addresses for Windows 130/0005 (tenhou.exe.txt):
    // - 0x00485fe0: void __cdecl FUN_00485fe0(HWND) (sends WM_CLOSE to 0xfb8 clock & 0xfa8.. action buttons)
    // - 0x00489c40: void __thiscall FUN_00489c40(void *tableState, StringObj *xmlObj)
    //   where [xmlObj + 4] is the NUL-terminated XML frame string (tenhou.exe.c:93584).
    const clearButtonsAddr = mainMod.base.add(0x85fe0);
    const pushNodeAddr = mainMod.base.add(0x89c40);
    const clearActionButtons = new NativeFunction(clearButtonsAddr, 'void', ['pointer'], 'mscdecl');

    let tableHwnd = null;
    let inCleanup = false;

    // Capture the table HWND whenever Origin calls FUN_00485fe0 (e.g. during INIT).
    Interceptor.attach(clearButtonsAddr, {
        onEnter(args) {
            if (!inCleanup && !args[0].isNull()) {
                tableHwnd = args[0];
            }
        },
    });

    // Clear pending interactive state right before FUN_00489c40 processes turn-advancing frames.
    Interceptor.attach(pushNodeAddr, {
        onEnter(args) {
            if (inCleanup || !tableHwnd) return;
            const xmlObj = args[0];
            const tableState = this.context.ecx;
            if (xmlObj.isNull() || tableState.isNull()) return;
            const strPtr = xmlObj.add(4).readPointer();
            if (strPtr.isNull()) return;
            const xml = strPtr.readCString();
            if (!shouldClearInteractiveState(xml)) return;
            tableState.add(0x38).writeU8(0);
            tableState.add(0x40).writeU16(0);
            inCleanup = true;
            try {
                clearActionButtons(tableHwnd);
            } finally {
                inCleanup = false;
            }
        },
    });

    passiveCleanupInstalled = true;
}

function installHooks() {
    for (const mod of ['wsock32.dll', 'ws2_32.dll']) {
        installDnsHook(mod);
        installConnectHook(mod);
    }
    installPassiveCleanupHook();
}

rpc.exports = {
    configure(host, port) {
        targetHost = String(host || '127.0.0.1');
        targetPort = Number(port);
        installHooks();
        send({
            kind: 'configured',
            host: targetHost,
            port: targetPort,
            hooks: hookedAddresses.size,
            passiveCleanup: passiveCleanupInstalled,
        });
    },
};

installHooks();
