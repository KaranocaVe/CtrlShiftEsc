pub mod common;

#[cfg(target_os = "macos")]
pub mod macos;

#[cfg(target_os = "linux")]
pub mod linux;

#[cfg(target_os = "windows")]
pub mod windows;

use ctrlshiftesc_core::{CoreEngine, CoreError};

#[cfg(target_os = "macos")]
pub type DefaultPlatformProvider = macos::MacOsProvider;

#[cfg(target_os = "linux")]
pub type DefaultPlatformProvider = linux::LinuxProvider;

#[cfg(target_os = "windows")]
pub type DefaultPlatformProvider = windows::WindowsProvider;

/// Creates the native [`ctrlshiftesc_core::PlatformProvider`] for the current host OS.
pub fn create_default_provider() -> Result<DefaultPlatformProvider, CoreError> {
    #[cfg(target_os = "macos")]
    {
        macos::MacOsProvider::new()
    }
    #[cfg(target_os = "linux")]
    {
        linux::LinuxProvider::new()
    }
    #[cfg(target_os = "windows")]
    {
        windows::WindowsProvider::new()
    }
}

/// Convenience helper that constructs a [`CoreEngine`] wired to the native host provider.
pub fn create_default_engine() -> Result<CoreEngine<DefaultPlatformProvider>, CoreError> {
    Ok(CoreEngine::new(create_default_provider()?))
}
