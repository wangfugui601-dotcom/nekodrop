// SPDX-License-Identifier: GPL-2.0-only
// Dynamic-island receive notice: a top-centre pill that appears while a
// transfer is receiving (flowing progress bar + percent), turns into an
// "已接收" notice when stored, then shrinks away. It is its own topmost
// no-activate window, so Drop can stay hidden in the tray/background.
// Clicking the done notice opens the receive folder.
use super::*;
use nekodrop_win_shell::chrome;

const W: f32 = 460.;
const H: f32 = 96.;

pub struct Island {
    state: live::IslandState,
    deadline: Option<Instant>,
    hover: bool,
    thumb_path: String,
    thumb: Option<std::sync::Arc<RenderImage>>,
}

fn load_thumb(path: &str) -> Option<std::sync::Arc<RenderImage>> {
    if path.is_empty() || std::fs::metadata(path).map_or(true, |m| m.len() > 32_000_000) {
        return None;
    }
    let img = image::ImageReader::open(path).ok()?.decode().ok()?;
    let small = img.thumbnail(160, 160).to_rgba8();
    let (w, h) = small.dimensions();
    let mut bits = image::RgbaImage::from_raw(w, h, small.into_raw())?;
    for px in bits.pixels_mut() {
        px.0.swap(0, 2); // GPUI wants BGRA
    }
    Some(std::sync::Arc::new(RenderImage::new(vec![image::Frame::new(bits)])))
}

/// Blue progress ring with a stop square while receiving, full ring with a
/// check when done — the Mac AirDrop notice's right-hand control.
fn ring(progress: f32, done: bool) -> Div {
    let (cx, cy, r) = (W - 48., H / 2., 17.);
    at(cx - 24., cy - 24., 48., 48.).child(
        canvas(|_, _, _| (), move |b, _, win, _| {
            let c = b.center();
            let arc = |from: f32, to: f32, color: Rgba, width: f32, win: &mut Window| {
                let steps = ((to - from).abs() * 90.).ceil().max(2.) as usize;
                let mut path = PathBuilder::stroke(px(width));
                for i in 0..=steps {
                    let a = -std::f32::consts::FRAC_PI_2
                        + std::f32::consts::TAU * (from + (to - from) * i as f32 / steps as f32);
                    let pt = c + point(px(r * a.cos()), px(r * a.sin()));
                    if i == 0 { path.move_to(pt) } else { path.line_to(pt) }
                }
                if let Ok(shape) = path.build() {
                    win.paint_path(shape, color);
                }
            };
            let mut track = rgb(0x0a84ff);
            track.a = 0.22;
            arc(0., 1., track, 3.5, win);
            arc(0., progress.clamp(0.001, 1.), rgb(0x0a84ff), 3.5, win);
            if done {
                let mut path = PathBuilder::stroke(px(2.6));
                path.move_to(c + point(px(-6.), px(0.5)));
                path.line_to(c + point(px(-1.8), px(4.8)));
                path.line_to(c + point(px(6.5), px(-4.5)));
                if let Ok(shape) = path.build() {
                    win.paint_path(shape, rgb(0x0a84ff));
                }
            } else {
                win.paint_quad(
                    fill(
                        Bounds::new(c - point(px(4.5), px(4.5)), size(px(9.), px(9.))),
                        rgb(0x0a84ff),
                    )
                    .corner_radii(px(2.)),
                );
            }
        })
        .size_full(),
    )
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
                if island.thumb_path != next.thumb {
                    island.thumb = load_thumb(&next.thumb);
                    island.thumb_path = next.thumb.clone();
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
                    thumb_path: String::new(),
                    thumb: None,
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
        let dark = skin::style().dark;
        let (ink, sub_ink) = if dark { (0xf5f6fa, 0xa7adb8) } else { (0x1a1a1c, 0x6e6e73) };
        let folder = self.state.folder.clone();
        let detail = if self.state.detail.is_empty() {
            self.state.main.clone()
        } else {
            self.state.detail.clone()
        };
        let from = if receiving {
            format!("来自“{}”", self.state.sender)
        } else {
            format!("来自“{}” · 已接收", self.state.sender)
        };
        let badge = match self.state.kind.as_str() {
            "photo" => ("图", 0x30b0c7),
            "video" => ("影", 0xbf5af2),
            "audio" => ("音", 0xff375f),
            "doc" => ("文", 0xff9f0a),
            "multi" => ("叠", 0x0a84ff),
            _ => ("档", 0x8e8e93),
        };
        let thumb = self.thumb.clone();
        let _ = material::root(w, cx, true);
        let mut glass = rgb(if dark { 0x1c1e24 } else { 0xf2f2f7 });
        glass.a = 0.82;
        div()
            .id("island")
            .size_full()
            .relative()
            .overflow_hidden()
            .rounded(px(28.))
            .bg(glass)
            .border_1()
            .border_color({
                let mut c = rgb(if dark { 0xffffff } else { 0x000000 });
                c.a = 0.14;
                c
            })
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
                click(at(0., 0., W, H), 7, cx, move |island: &mut Island, w, _| {
                    if !island.state.receiving && !folder.is_empty() {
                        let _ = std::process::Command::new("explorer.exe")
                            .arg(super::pages::shell_display_path(std::path::Path::new(&folder)))
                            .spawn();
                        w.remove_window();
                    }
                })
                // Left: thumbnail (done photo) or type tile, with type badge.
                .child(
                    at(16., 16., 64., 64.)
                        .rounded(px(14.))
                        .overflow_hidden()
                        .bg(rgb(badge.1))
                        .when_some(thumb, |d, t| {
                            d.child(img(t).size_full().object_fit(ObjectFit::Cover))
                        })
                        .when(self.thumb.is_none(), |d| {
                            d.child(strong(center(32., 32., 64., badge.0, 24., 0xffffff)))
                        }),
                )
                .child(
                    at(66., 66., 22., 22.)
                        .rounded(px(11.))
                        .bg(rgb(0x0a84ff))
                        .border_2()
                        .border_color(rgb(if dark { 0x1c1e24 } else { 0xf2f2f7 }))
                        .child(strong(center(11., 11., 22., badge.0, 10., 0xffffff))),
                )
                // Middle: title / composition / sender.
                .child(strong(txt(96., 30., W - 190., "隔空投送", 16., ink)))
                .child(txt(96., 52., W - 190., detail, 13., ink))
                .child(txt(96., 72., W - 190., from, 12., sub_ink))
                // Right: progress ring.
                .child(ring(self.state.progress, !receiving)),
            )
    }
}
