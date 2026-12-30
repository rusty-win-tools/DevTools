#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod tools;
mod work;

fn main() {
    pulse_ui::run("DevTools", app::DevTools::new);
}
