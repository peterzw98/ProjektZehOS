// Prueft std, Threads und Unwinding (panic::catch_unwind ueber libgcc_s) gegen das Sysroot.
use std::panic;
use std::thread;

fn main() {
    let summe: u32 = thread::spawn(|| (1..=3).sum()).join().unwrap();
    let gefangen = panic::catch_unwind(|| panic!("absichtlich")).is_err();
    println!("sysroot-check-rust ok {summe} {gefangen}");
    std::process::exit(if summe == 6 && gefangen { 0 } else { 1 });
}
