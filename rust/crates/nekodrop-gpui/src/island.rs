// SPDX-License-Identifier: GPL-2.0-only
// Dynamic-island receive notice: a top-centre pill that appears while a
// transfer is receiving (flowing progress bar + percent), turns into an
// "已接收" notice when stored, then shrinks away. It is its own topmost
// no-activate window, so Drop can stay hidden in the tray/background.
// Clicking the done notice opens the receive folder.
use super::*;
use nekodrop_win_shell::chrome;

const W: f32 = 427.;
const H: f32 = 64.;

pub struct Island {
    state: live::IslandState,
    deadline: Option<Instant>,
    hover: bool,
}

/// Mirror the snapshot's island state into the island window: open it on
/// first sight, update it in place while receiving, close it when cleared.
pub fn sync(state: &Option<live::IslandState>, cx: &mut App) {
    let existing = cx
        .windows()
        .iter()
        .filter_map(|h| h.downcast::<Island>())
        .next();
    match (state, existing) {
        (Some(next), Some(handle)) => {
            let next = next.clone();
            let _ = handle.update(cx, |island, w, cx| {
                if island.state.seq != next.seq || island.state.receiving != next.receiving {
                    island.deadline = (!next.receiving)
                        .then(|| Instant::now() + std::time::Duration::from_millis(3400));
                }
                island.state = next;
                place_top(w, island.state.top_offset);
                cx.notify();
            });
        }
        (Some(next), None) => open(next.clone(), cx),
        (None, Some(handle)) => {
            let _ = handle.update(cx, |_, w, _| w.remove_window());
        }
        (None, None) => {}
    }
}

fn place_top(w: &Window, top_offset: f32) {
    let pt = chrome::cursor_position();
    let (screen, _) = chrome::monitor_rects_at(pt);
    let scale = chrome::dpi_scale_at(pt, Default::default()) as f32;
    let width = (W * scale).round() as i32;
    let height = (H * scale).round() as i32;
    let rect = chrome::PixelRect {
        left: screen.left + (screen.width() - width) / 2,
        top: screen.top + (top_offset * scale).round() as i32,
        right: screen.left + (screen.width() - width) / 2 + width,
        bottom: screen.top + (top_offset * scale).round() as i32 + height,
    };
    placement::place(w, rect);
    // Above the Mac-style menu bar and every other topmost bar, no focus steal.
    let hwnd = placement::handle(w);
    if hwnd != 0 {
        chrome::set_floating_ex_style(hwnd, true);
        use windows_sys::Win32::UI::WindowsAndMessaging::{
            HWND_TOPMOST, SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOSIZE, SetWindowPos,
        };
        unsafe {
            SetWindowPos(
                hwnd as _,
                HWND_TOPMOST,
                0,
                0,
                0,
                0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE,
            );
        }
    }
}

fn open(state: live::IslandState, cx: &mut App) {
    let top_offset = state.top_offset;
    let _ = cx.open_window(
        WindowOptions {
            window_bounds: Some(WindowBounds::Windowed(Bounds::new(
                point(px(0.), px(0.)),
                size(px(W), px(H)),
            ))),
            titlebar: None,
            is_resizable: false,
            is_minimizable: false,
            kind: WindowKind::PopUp,
            ..Default::default()
        },
        move |win, cx| {
            place_top(win, top_offset);
            placement::install_caption(win, false, false);
            win.set_window_title("Drop");
            cx.new(|cx| {
                // Tick so the done notice can shrink away on its deadline
                // and the glow can flow while receiving.
                cx.spawn(async move |weak, cx| loop {
                    cx.background_executor()
                        .timer(std::time::Duration::from_millis(50))
                        .await;
                    let alive = weak
                        .update(cx, |island: &mut Island, cx| {
                            if !island.hover
                                && island
                                    .deadline
                                    .is_some_and(|d| Instant::now() >= d)
                            {
                                island.deadline = None;
                                island.state.seq = u64::MAX;
                            }
                            cx.notify();
                        })
                        .is_ok();
                    if !alive {
                        break;
                    }
                })
                .detach();
                Island {
                    deadline: (!state.receiving)
                        .then(|| Instant::now() + std::time::Duration::from_millis(3400)),
                    state,
                    hover: false,
                }
            })
        },
    );
}

impl Render for Island {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        // Deadline passed: close ourselves (snapshot state may lag behind).
        if self.state.seq == u64::MAX {
            w.remove_window();
        }
        let receiving = self.state.receiving;
        let pct = (self.state.progress.clamp(0., 1.) * 100.).round() as i32;
        let main = self.state.main.clone();
        let sub = self.state.sub.clone();
        let folder = self.state.folder.clone();
        let bar_w = (W - 44.) * self.state.progress.clamp(0., 1.);
        div()
            .id("island")
            .size_full()
            .relative()
            .overflow_hidden()
            .rounded(px(H / 2.))
            .bg(rgb(0x14161c))
            .border_1()
            .border_color(rgb(0x2c2f38))
            .font_family(ui_face())
            .on_hover(cx.listener(|island, hovered: &bool, _, cx| {
                island.hover = *hovered;
                if *hovered {
                    island.deadline = None;
                } else if !island.state.receiving {
                    island.deadline =
                        Some(Instant::now() + std::time::Duration::from_millis(1600));
                }
                cx.notify();
            }))
            .child(
                click(
                    at(0., 0., W, H),
                    7,
                    cx,
                    move |island: &mut Island, w, _| {
                        if !island.state.receiving && !folder.is_empty() {
                            let _ = std::process::Command::new("explorer.exe")
                                .arg(super::pages::shell_display_path(std::path::Path::new(&folder)))
                                .spawn();
                            w.remove_window();
                        }
                    },
                )
                .child(
                    at(18., H / 2. - 5., 10., 10.)
                        .rounded(px(5.))
                        .bg(rgb(if receiving { 0xa79bff } else { 0x34d399 })),
                )
                .child(strong(txt(38., 22., W - 110., main, 13., 0xf5f6fa)))
                .child(txt(38., 42., W - 110., sub, 11., 0x9aa0ae))
                .child(strong(txt(
                    W - 64.,
                    H / 2.,
                    48.,
                    if receiving {
                        format!("{pct}%")
                    } else {
                        "已接收".to_owned()
                    },
                    12.,
                    0xf5f6fa,
                )))
                .child(at(22., H - 9., W - 44., 3.).rounded(px(1.5)).bg(rgb(0x2c2f38)))
                .child(
                    at(22., H - 9., bar_w.max(3.), 3.)
                        .rounded(px(1.5))
                        .bg(rgb(0xa79bff)),
                ),
            )
    }
}
