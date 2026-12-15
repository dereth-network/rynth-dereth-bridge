//! rynth-dereth-bridge: the program a Dereth `[process]` package starts. It runs the Rynth sidecar (a
//! self-contained 32-bit .NET program, shipped zipped in the package) from the plugin's data folder,
//! with acclient's game clock page already held for it.
//!
//! RynthAi's meta expressions and RynthDefective's day/night timer read acclient's game clock at
//! 0x008379A8 without probing; in any other process a fault there can't be caught. The headless host
//! commits a zeroed page there once it starts, but in a 32-bit process the .NET runtime has taken
//! the address by then in about 3 starts in 10. So the sidecar is created suspended, the 64 KiB
//! around the clock is reserved in it and the clock's page committed (zeroed, read-write) before its
//! first instruction, and only then is it let go.
//!
//! What it does, in order:
//! 1. the package's folder is this program's; its id is `plugin.toml`'s `id`;
//! 2. the data folder is the client's `plugin-data/<id>` beside the `plugins` folder the package is
//!    in (else `$DERETH_SETTINGS_DIR/plugin-data/<id>`, else `%APPDATA%\Dereth\client\plugin-data\<id>`);
//! 3. `sidecar.zip` is unpacked to `<data>\runtime` when it differs from what is there (Windows'
//!    own `tar.exe`);
//! 4. `<data>\runtime\rynth-sidecar.exe bridge --data <data> --package <package>` (or this program's
//!    own arguments, when it has any) is started suspended, with no window, its standard handles this
//!    program's own (so its error output is the host's log, and the endpoint and token in the
//!    environment reach it). It isn't tied to this program: the client ends this program as it
//!    unloads the plugin, and the sidecar then has its `bye` to stop its plugins (RynthAi saves its
//!    settings as it stops); it ends by itself when its connection does;
//! 5. the clock page, then resume, wait, and exit with its exit code.

#![windows_subsystem = "windows"]

use std::ffi::{c_void, OsStr, OsString};
use std::io::Write;
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};

type Handle = *mut c_void;
type Bool = i32;

const CLOCK_GRANULE: usize = 0x0083_0000;
const CLOCK_PAGE: usize = 0x0083_7000;
const GRANULE: usize = 0x1_0000;
const PAGE: usize = 0x1000;

const MEM_COMMIT: u32 = 0x1000;
const MEM_RESERVE: u32 = 0x2000;
const PAGE_NOACCESS: u32 = 0x01;
const PAGE_READWRITE: u32 = 0x04;
const CREATE_SUSPENDED: u32 = 0x4;
const CREATE_NO_WINDOW: u32 = 0x0800_0000;
const CREATE_UNICODE_ENVIRONMENT: u32 = 0x400;
const STARTF_USESTDHANDLES: u32 = 0x100;
const STD_INPUT_HANDLE: u32 = -10i32 as u32;
const STD_OUTPUT_HANDLE: u32 = -11i32 as u32;
const STD_ERROR_HANDLE: u32 = -12i32 as u32;
const INFINITE: u32 = 0xFFFF_FFFF;
const HANDLE_FLAG_INHERIT: u32 = 1;

#[repr(C)]
struct StartupInfo {
    cb: u32,
    reserved: *mut u16,
    desktop: *mut u16,
    title: *mut u16,
    x: u32,
    y: u32,
    x_size: u32,
    y_size: u32,
    x_count_chars: u32,
    y_count_chars: u32,
    fill_attribute: u32,
    flags: u32,
    show_window: u16,
    reserved2_len: u16,
    reserved2: *mut u8,
    std_input: Handle,
    std_output: Handle,
    std_error: Handle,
}

#[repr(C)]
#[derive(Default)]
struct ProcessInformation {
    process: usize,
    thread: usize,
    process_id: u32,
    thread_id: u32,
}

#[repr(C)]
#[derive(Default)]
struct MemoryBasicInformation32 {
    base: u32,
    allocation_base: u32,
    allocation_protect: u32,
    region_size: u32,
    state: u32,
    protect: u32,
    kind: u32,
}

#[link(name = "kernel32")]
extern "system" {
    fn CreateProcessW(
        application: *const u16,
        command_line: *mut u16,
        process_attributes: *const c_void,
        thread_attributes: *const c_void,
        inherit_handles: Bool,
        flags: u32,
        environment: *const c_void,
        current_directory: *const u16,
        startup: *const StartupInfo,
        info: *mut ProcessInformation,
    ) -> Bool;
    fn VirtualAllocEx(process: Handle, address: *mut c_void, size: usize, kind: u32, protect: u32) -> *mut c_void;
    fn VirtualQueryEx(process: Handle, address: *const c_void, info: *mut MemoryBasicInformation32, len: usize) -> usize;
    fn ResumeThread(thread: Handle) -> u32;
    fn TerminateProcess(process: Handle, code: u32) -> Bool;
    fn WaitForSingleObject(handle: Handle, ms: u32) -> u32;
    fn GetExitCodeProcess(process: Handle, code: *mut u32) -> Bool;
    fn CloseHandle(handle: Handle) -> Bool;
    fn GetStdHandle(which: u32) -> Handle;
    fn SetHandleInformation(handle: Handle, mask: u32, flags: u32) -> Bool;
    fn GetLastError() -> u32;
}

fn wide(s: &OsStr) -> Vec<u16> {
    s.encode_wide().chain(std::iter::once(0)).collect()
}

/// One line to the host's log (standard error, when there is one) and to `<data>\logs\launcher.log`.
struct Log(Option<PathBuf>);

impl Log {
    fn say(&self, line: &str) {
        let _ = writeln!(std::io::stderr(), "rynth-dereth-bridge: {line}");
        if let Some(path) = &self.0 {
            if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(path) {
                let _ = writeln!(f, "{} {line}", now());
            }
        }
    }
}

fn now() -> String {
    let t = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0);
    format!("{t}")
}

/// `id = "…"` from the package's `plugin.toml`.
fn package_id(package: &Path) -> Option<String> {
    let text = std::fs::read_to_string(package.join("plugin.toml")).ok()?;
    for line in text.lines() {
        let line = line.trim();
        if line.starts_with('[') {
            break;
        }
        if let Some(rest) = line.strip_prefix("id") {
            let rest = rest.trim_start();
            if let Some(v) = rest.strip_prefix('=') {
                let v = v.trim();
                let v = v.split('#').next().unwrap_or(v).trim();
                return Some(v.trim_matches('"').to_owned());
            }
        }
    }
    None
}

/// The plugin's data folder in the client's settings folder.
fn data_dir(package: &Path, id: &str) -> PathBuf {
    if let Some(parent) = package.parent() {
        if parent
            .file_name()
            .is_some_and(|n| n.to_string_lossy().eq_ignore_ascii_case("plugins"))
        {
            if let Some(settings) = parent.parent() {
                return settings.join("plugin-data").join(id);
            }
        }
    }
    if let Some(s) = std::env::var_os("DERETH_SETTINGS_DIR").filter(|s| !s.is_empty()) {
        return PathBuf::from(s).join("plugin-data").join(id);
    }
    let appdata = std::env::var_os("APPDATA").unwrap_or_default();
    PathBuf::from(appdata).join("Dereth").join("client").join("plugin-data").join(id)
}

/// Unpacks `sidecar.zip` into `<data>\runtime` unless what is there came from this same zip.
fn unpack(package: &Path, data: &Path, log: &Log) -> Result<PathBuf, String> {
    let zip = package.join("sidecar.zip");
    let runtime = data.join("runtime");
    let meta = std::fs::metadata(&zip).map_err(|e| format!("{}: {e}", zip.display()))?;
    let modified = meta
        .modified()
        .ok()
        .and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok())
        .map(|d| d.as_secs())
        .unwrap_or(0);
    let want = format!("{} {}", meta.len(), modified);
    let stamp = runtime.join("unpacked-from.txt");
    if std::fs::read_to_string(&stamp).ok().as_deref() == Some(want.as_str()) && runtime.join("rynth-sidecar.exe").is_file() {
        return Ok(runtime);
    }
    log.say(&format!("unpacking the sidecar into {}", runtime.display()));
    if runtime.exists() {
        // Keep the dats linked beside the sidecar: they are the player's, and large.
        for entry in std::fs::read_dir(&runtime).map_err(|e| e.to_string())?.flatten() {
            let name = entry.file_name();
            if name.to_string_lossy().to_ascii_lowercase().ends_with(".dat") {
                continue;
            }
            let p = entry.path();
            let _ = if p.is_dir() { std::fs::remove_dir_all(&p) } else { std::fs::remove_file(&p) };
        }
    }
    std::fs::create_dir_all(&runtime).map_err(|e| e.to_string())?;
    let system = std::env::var_os("SystemRoot").map_or_else(|| PathBuf::from(r"C:\Windows"), PathBuf::from);
    let tar = system.join("System32").join("tar.exe");
    let mut cmd = std::process::Command::new(&tar);
    {
        use std::os::windows::process::CommandExt;
        cmd.creation_flags(CREATE_NO_WINDOW);
    }
    let status = cmd
        .arg("-xf")
        .arg(&zip)
        .arg("-C")
        .arg(&runtime)
        .stdin(std::process::Stdio::null())
        .stdout(std::process::Stdio::null())
        .status()
        .map_err(|e| format!("{}: {e}", tar.display()))?;
    if !status.success() {
        return Err(format!("tar.exe could not unpack {} ({status})", zip.display()));
    }
    std::fs::write(&stamp, want).map_err(|e| e.to_string())?;
    Ok(runtime)
}

/// A command line from arguments, quoted as the C runtime reads them.
fn quote(args: &[OsString]) -> OsString {
    let mut out = OsString::new();
    for (i, a) in args.iter().enumerate() {
        if i > 0 {
            out.push(" ");
        }
        let s = a.to_string_lossy();
        if !s.is_empty() && !s.contains([' ', '\t', '"']) {
            out.push(a);
            continue;
        }
        let mut q = String::from("\"");
        let mut backslashes = 0;
        for c in s.chars() {
            match c {
                '\\' => backslashes += 1,
                '"' => {
                    q.push_str(&"\\".repeat(backslashes * 2 + 1));
                    q.push('"');
                    backslashes = 0;
                }
                _ => {
                    q.push_str(&"\\".repeat(backslashes));
                    q.push(c);
                    backslashes = 0;
                }
            }
        }
        q.push_str(&"\\".repeat(backslashes * 2));
        q.push('"');
        out.push(q);
    }
    out
}

/// What is at the clock page in `process`, one line.
fn describe(process: Handle) -> String {
    let mut m = MemoryBasicInformation32::default();
    let n = unsafe {
        VirtualQueryEx(process, CLOCK_PAGE as *const c_void, &mut m, std::mem::size_of::<MemoryBasicInformation32>())
    };
    if n == 0 {
        return format!("VirtualQueryEx failed ({})", unsafe { GetLastError() });
    }
    format!(
        "state 0x{:X} type 0x{:X} protect 0x{:X}, allocation 0x{:08X}, region 0x{:08X}+0x{:X}",
        m.state, m.kind, m.protect, m.allocation_base, m.base, m.region_size
    )
}

/// The granule around the clock reserved and its page committed, in the suspended `process`.
fn hold_clock_page(process: Handle) -> Result<(), String> {
    let reserved = unsafe { VirtualAllocEx(process, CLOCK_GRANULE as *mut c_void, GRANULE, MEM_RESERVE, PAGE_NOACCESS) };
    if reserved.is_null() {
        return Err(format!(
            "the clock's granule at 0x{CLOCK_GRANULE:08X} is taken ({}; error {})",
            describe(process),
            unsafe { GetLastError() }
        ));
    }
    let page = unsafe { VirtualAllocEx(process, CLOCK_PAGE as *mut c_void, PAGE, MEM_COMMIT, PAGE_READWRITE) };
    if page.is_null() {
        return Err(format!("the clock's page could not be committed (error {})", unsafe { GetLastError() }));
    }
    Ok(())
}

fn run() -> Result<u32, String> {
    let exe = std::env::current_exe().map_err(|e| e.to_string())?;
    let package = exe.parent().ok_or("no package folder")?.to_path_buf();
    let id = package_id(&package).ok_or("plugin.toml names no id")?;
    let data = data_dir(&package, &id);
    std::fs::create_dir_all(data.join("logs")).map_err(|e| format!("{}: {e}", data.display()))?;
    let log = Log(Some(data.join("logs").join("launcher.log")));
    log.say(&format!("package {} ({id}), data {}", package.display(), data.display()));

    let runtime = match unpack(&package, &data, &log) {
        Ok(r) => r,
        Err(e) => {
            log.say(&e);
            return Err(e);
        }
    };
    let sidecar = runtime.join("rynth-sidecar.exe");
    let mut argv: Vec<OsString> = vec![sidecar.clone().into_os_string()];
    let own: Vec<OsString> = std::env::args_os().skip(1).collect();
    if own.is_empty() {
        argv.extend([
            OsString::from("bridge"),
            OsString::from("--data"),
            data.clone().into_os_string(),
            OsString::from("--package"),
            package.clone().into_os_string(),
        ]);
    } else {
        argv.extend(own);
    }

    // Our standard handles become the sidecar's: the host's log on standard error.
    let (input, output, error) = unsafe {
        (GetStdHandle(STD_INPUT_HANDLE), GetStdHandle(STD_OUTPUT_HANDLE), GetStdHandle(STD_ERROR_HANDLE))
    };
    for h in [input, output, error] {
        if !h.is_null() && h as isize != -1 {
            unsafe { SetHandleInformation(h, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT) };
        }
    }
    let app = wide(sidecar.as_os_str());
    let dir = wide(runtime.as_os_str());
    for attempt in 1..=5 {
        let mut line = wide(&quote(&argv));
        let startup = StartupInfo {
            cb: std::mem::size_of::<StartupInfo>() as u32,
            reserved: std::ptr::null_mut(),
            desktop: std::ptr::null_mut(),
            title: std::ptr::null_mut(),
            x: 0,
            y: 0,
            x_size: 0,
            y_size: 0,
            x_count_chars: 0,
            y_count_chars: 0,
            fill_attribute: 0,
            flags: STARTF_USESTDHANDLES,
            show_window: 0,
            reserved2_len: 0,
            reserved2: std::ptr::null_mut(),
            std_input: input,
            std_output: output,
            std_error: error,
        };
        let mut pi = ProcessInformation::default();
        let ok = unsafe {
            CreateProcessW(
                app.as_ptr(),
                line.as_mut_ptr(),
                std::ptr::null(),
                std::ptr::null(),
                1,
                CREATE_SUSPENDED | CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT,
                std::ptr::null(),
                dir.as_ptr(),
                &startup,
                &mut pi,
            )
        };
        if ok == 0 {
            let e = format!("{}: could not start it (error {})", sidecar.display(), unsafe { GetLastError() });
            log.say(&e);
            return Err(e);
        }
        let (process, thread) = (pi.process as Handle, pi.thread as Handle);
        match hold_clock_page(process) {
            Ok(()) => log.say(&format!("sidecar pid {}: clock page held ({})", pi.process_id, describe(process))),
            Err(why) if attempt < 5 => {
                log.say(&format!("sidecar pid {}: {why}; starting it again", pi.process_id));
                unsafe {
                    TerminateProcess(process, 1);
                    WaitForSingleObject(process, INFINITE);
                    CloseHandle(thread);
                    CloseHandle(process);
                }
                continue;
            }
            Err(why) => log.say(&format!("sidecar pid {}: {why}; going on without it", pi.process_id)),
        }
        unsafe {
            ResumeThread(thread);
            CloseHandle(thread);
            WaitForSingleObject(process, INFINITE);
            let mut code = 1u32;
            GetExitCodeProcess(process, &mut code);
            CloseHandle(process);
            log.say(&format!("sidecar ended, exit {code}"));
            return Ok(code);
        }
    }
    Err("the sidecar could not be started".into())
}

fn main() {
    let code = match run() {
        Ok(code) => code,
        Err(e) => {
            let _ = writeln!(std::io::stderr(), "rynth-dereth-bridge: {e}");
            1
        }
    };
    std::process::exit(code as i32);
}
