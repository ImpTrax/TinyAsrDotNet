param([string]$Rid = [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$source = Join-Path $root upstream
$pin = (Get-Content "$PSScriptRoot/upstream.sha" -Raw).Trim()
$head = git -C $source rev-parse HEAD
if ($LASTEXITCODE -or $head -ne $pin -or (git -C $source status --porcelain --untracked-files=no)) {
    throw "Expected clean tinyasr source at $pin"
}
$work = "$PSScriptRoot/obj/$Rid"
$destination = "$root/artifacts/runtimes/$Rid/native"
New-Item -ItemType Directory -Force $work, $destination | Out-Null
Copy-Item "$source/src" $work -Recurse -Force
Copy-Item "$source/LICENSE" $work -Force
$manifest = Get-Content "$source/Cargo.toml" -Raw
$original = 'crate-type = ["rlib", "staticlib"]'
if (!$manifest.Contains($original)) { throw "Review upstream crate types" }
$manifest.Replace($original, 'crate-type = ["cdylib"]') | Set-Content "$work/Cargo.toml"
@"

#[allow(unsafe_code)]
#[unsafe(no_mangle)]
pub extern "C" fn tasrnet_abi_version() -> u32 { 1 }

#[allow(unsafe_code)]
#[unsafe(no_mangle)]
pub extern "C" fn tasrnet_upstream_commit() -> *const core::ffi::c_char {
    b"$pin\0".as_ptr().cast()
}
"@ | Add-Content "$work/src/lib.rs"
$library = switch -Wildcard ($Rid) {
    'win-*' { 'tinyasr.dll' }
    'linux-*' { 'libtinyasr.so' }
    'osx-*' { 'libtinyasr.dylib' }
    default { throw "Unsupported RID $Rid" }
}
if ($Rid -ne [Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier) {
    throw "Build on a native $Rid runner"
}
cargo build --release --features c-api --manifest-path "$work/Cargo.toml" --target-dir "$work/target"
if ($LASTEXITCODE) { throw "Cargo build failed" }
Copy-Item "$work/target/release/$library" $destination -Force
