//! アクセシビリティ API でウインドウ単位に前面へ出す・最小化を戻す。
//!
//! CGWindowID との対応づけに非公開の `_AXUIElementGetWindow` を使うので、`dlsym` で引く。
//! 無い・許可が無い・窓が引けないときは `None` / `false` を返し、呼び側がアプリ単位へ戻る。

use std::collections::HashMap;
use std::ffi::{c_void, CStr};
use std::ptr::NonNull;
use std::sync::OnceLock;

use objc2_core_foundation::{CFArray, CFBoolean, CFRetained, CFString, CFType, CGPoint, CGSize};

use super::control::Rect;

#[link(name = "ApplicationServices", kind = "framework")]
extern "C" {
    fn AXUIElementCreateApplication(pid: i32) -> *const CFType;
    fn AXUIElementCopyAttributeValue(
        element: *const CFType,
        attribute: *const CFString,
        value: *mut *const CFType,
    ) -> i32;
    fn AXUIElementSetAttributeValue(
        element: *const CFType,
        attribute: *const CFString,
        value: *const CFType,
    ) -> i32;
    fn AXUIElementPerformAction(element: *const CFType, action: *const CFString) -> i32;
    fn AXUIElementSetMessagingTimeout(element: *const CFType, seconds: f32) -> i32;
    fn AXUIElementCreateSystemWide() -> *const CFType;
    fn AXUIElementGetPid(element: *const CFType, pid: *mut i32) -> i32;
    fn AXValueGetValue(value: *const CFType, kind: u32, out: *mut c_void) -> u8;
    fn AXValueCreate(kind: u32, value: *const c_void) -> *const CFType;
    fn AXUIElementIsAttributeSettable(
        element: *const CFType,
        attribute: *const CFString,
        settable: *mut u8,
    ) -> i32;
}

/// AXValue に包める型。`KIND` は、その型に対応する `AXValueType`。
trait AxValue {
    const KIND: u32;
}

impl AxValue for CGPoint {
    /// `kAXValueCGPointType`
    const KIND: u32 = 1;
}

impl AxValue for CGSize {
    /// `kAXValueCGSizeType`
    const KIND: u32 = 2;
}

type GetWindow = unsafe extern "C" fn(*const CFType, *mut u32) -> i32;

/// 応答しないアプリで読み取りスレッドを長く止めない。
const MESSAGING_TIMEOUT_SECS: f32 = 0.25;

fn get_window() -> Option<GetWindow> {
    static F: OnceLock<Option<GetWindow>> = OnceLock::new();
    *F.get_or_init(|| {
        let ptr = super::audio::symbol(c"_AXUIElementGetWindow")?;
        // SAFETY: 実在するシンボルの型を、呼び側の宣言と揃えて読み替える。
        Some(unsafe { std::mem::transmute::<*mut c_void, GetWindow>(ptr.as_ptr()) })
    })
}

fn cf(s: &CStr) -> CFRetained<CFString> {
    CFString::from_str(&s.to_string_lossy())
}

fn copy(element: &CFType, attribute: &CStr) -> Option<CFRetained<CFType>> {
    let name = cf(attribute);
    let mut out: *const CFType = std::ptr::null();
    // SAFETY: 出力は Copy 規則で +1 の値。失敗時は書かれない。
    let status = unsafe { AXUIElementCopyAttributeValue(element, &*name, &mut out) };
    if status != 0 {
        return None;
    }
    NonNull::new(out as *mut CFType).map(|p| unsafe { CFRetained::from_raw(p) })
}

fn id_of(window: &CFType) -> Option<u32> {
    let f = get_window()?;
    let mut id = 0u32;
    // SAFETY: AXUIElement を渡し、出力は有効な u32 へ。
    (unsafe { f(window, &mut id) } == 0).then_some(id)
}

fn is_minimized(window: &CFType) -> bool {
    copy(window, c"AXMinimized").is_some_and(|v| {
        v.downcast_ref::<CFBoolean>()
            .is_some_and(|b: &CFBoolean| b.as_bool())
    })
}

/// システム全体の要素に掛けた値が、プロセス内のすべての AX 呼び出しに効く。
fn set_global_timeout() {
    static ONCE: OnceLock<()> = OnceLock::new();
    ONCE.get_or_init(|| {
        // SAFETY: Create 規則で +1。値はプロセス全体に残る。
        if let Some(p) = NonNull::new(unsafe { AXUIElementCreateSystemWide() } as *mut CFType) {
            let system = unsafe { CFRetained::from_raw(p) };
            unsafe { AXUIElementSetMessagingTimeout(&*system, MESSAGING_TIMEOUT_SECS) };
        }
    });
}

fn application(pid: i32) -> Option<CFRetained<CFType>> {
    if !crate::accessibility_trusted() {
        return None;
    }
    // SAFETY: Create 規則で +1。
    let app = NonNull::new(unsafe { AXUIElementCreateApplication(pid) } as *mut CFType)
        .map(|p| unsafe { CFRetained::from_raw(p) })?;
    set_global_timeout();
    Some(app)
}

/// アプリの AX の窓のうち、CGWindowID が `id` のもの。
fn find(app: &CFType, id: u32) -> Option<CFRetained<CFType>> {
    let list = copy(app, c"AXWindows")?;
    let list = list.downcast_ref::<CFArray>()?;
    (0..list.count()).find_map(|i| {
        // SAFETY: 範囲内の要素。配列が生きている間だけ借りるので、保持して返す。
        let p = NonNull::new(unsafe { list.value_at_index(i) } as *mut CFType)?;
        let w = unsafe { CFRetained::retain(p) };
        (id_of(&w) == Some(id)).then_some(w)
    })
}

/// AXValue に包まれた CGPoint / CGSize を読む。
fn read_value<T: AxValue + Default>(window: &CFType, attribute: &CStr) -> Option<T> {
    let value = copy(window, attribute)?;
    let mut out = T::default();
    // SAFETY: `T::KIND` は `T` に対応する種別なので、出力先は書かれる型と一致する。
    let ok = unsafe { AXValueGetValue(&*value, T::KIND, &mut out as *mut T as *mut c_void) };
    (ok != 0).then_some(out)
}

/// ウインドウの大きさ（ポイント）。AX で引けなければ `None`。
/// ★ Mission Control の間も本来の大きさを返す（`kCGWindowBounds` は縮小表示の大きさになる）。
pub(super) fn size(pid: i32, id: u32) -> Option<(f64, f64)> {
    let app = application(pid)?;
    let window = find(&app, id)?;
    let size: CGSize = read_value(&window, c"AXSize")?;
    Some((size.width, size.height))
}

/// ウインドウの位置と大きさ（グローバル座標、ポイント）。AX で引けなければ `None`。
pub(super) fn frame(pid: i32, id: u32) -> Option<Rect> {
    let app = application(pid)?;
    let window = find(&app, id)?;
    let size: CGSize = read_value(&window, c"AXSize")?;
    let at: CGPoint = read_value(&window, c"AXPosition")?;
    Some(Rect {
        x: at.x,
        y: at.y,
        w: size.width,
        h: size.height,
    })
}

/// ウインドウのタイトル。引けなければ `None`。
pub(super) fn title(pid: i32, id: u32) -> Option<String> {
    let app = application(pid)?;
    let window = find(&app, id)?;
    let title = copy(&window, c"AXTitle")?;
    Some(title.downcast_ref::<CFString>()?.to_string())
}

/// ウインドウの subrole。引けなければ `None`。
pub(super) fn subrole(pid: i32, id: u32) -> Option<String> {
    let app = application(pid)?;
    let window = find(&app, id)?;
    let role = copy(&window, c"AXSubrole")?;
    Some(role.downcast_ref::<CFString>()?.to_string())
}

/// アプリの AX の窓すべての、CGWindowID と subrole。
/// AX が使えない（許可が無い・窓の対応づけが無い・一覧が読めない）ときだけ `None`。
/// シートやポップオーバーのように AX の窓の一覧に載らないものは、含まれない。
pub(super) fn window_subroles(pid: i32) -> Option<HashMap<u32, String>> {
    let app = application(pid)?;
    get_window()?;
    let list = copy(&app, c"AXWindows")?;
    let list = list.downcast_ref::<CFArray>()?;
    Some(
        (0..list.count())
            .filter_map(|i| {
                // SAFETY: 範囲内の要素。配列が生きている間だけ借りる。
                let p = NonNull::new(unsafe { list.value_at_index(i) } as *mut CFType)?;
                let w = unsafe { p.as_ref() };
                let role = copy(w, c"AXSubrole")?;
                Some((id_of(w)?, role.downcast_ref::<CFString>()?.to_string()))
            })
            .collect(),
    )
}

/// 大きさの変更を受け付けるか。許可が無い・ウインドウを CGWindowID から引く手段が無いときは、変えられないので `Some(false)`。
/// ウインドウを今は引けない（別の Space・応答待ち）・問い合わせが失敗したときは、判定できないので `None`。
pub(super) fn resizable(pid: i32, id: u32) -> Option<bool> {
    if !crate::accessibility_trusted() || get_window().is_none() {
        return Some(false);
    }
    let app = application(pid)?;
    let window = find(&app, id)?;
    let name = cf(c"AXSize");
    let mut settable = 0u8;
    // SAFETY: 出力は有効な u8 へ。
    let status = unsafe { AXUIElementIsAttributeSettable(&*window, &*name, &mut settable) };
    (status == 0).then_some(settable != 0)
}

fn set_value<T: AxValue>(window: &CFType, attribute: &CStr, value: &T) -> bool {
    // SAFETY: Create 規則で +1。`T::KIND` は `T` に対応する種別で、`value` はその型の有効な値。
    let Some(p) = NonNull::new(
        unsafe { AXValueCreate(T::KIND, value as *const T as *const c_void) } as *mut CFType,
    ) else {
        return false;
    };
    let value = unsafe { CFRetained::from_raw(p) };
    let name = cf(attribute);
    unsafe { AXUIElementSetAttributeValue(window, &*name, &*value) == 0 }
}

/// ウインドウの大きさ（ポイント）を求める。アプリが丸めることがあるので、結果は読み直すこと。
pub(super) fn set_size(pid: i32, id: u32, (w, h): (f64, f64)) -> bool {
    let Some(window) = application(pid).and_then(|app| find(&app, id)) else {
        return false;
    };
    let size = CGSize {
        width: w,
        height: h,
    };
    set_value(&window, c"AXSize", &size)
}

/// ウインドウの左上の位置（グローバル座標、ポイント）を求める。
/// 窓の一覧に載らないパネルは、フォーカスのある窓から引く。
pub(super) fn set_position(pid: i32, id: u32, (x, y): (f64, f64)) -> bool {
    let Some(window) = application(pid).and_then(|app| {
        find(&app, id).or_else(|| copy(&app, c"AXFocusedWindow").filter(|w| id_of(w) == Some(id)))
    }) else {
        return false;
    };
    let at = CGPoint { x, y };
    set_value(&window, c"AXPosition", &at)
}

/// 位置・大きさ・位置の順で戻す。大きさの変更で位置がずれるアプリがあるので、位置は 2 回置く。
pub(super) fn place(pid: i32, id: u32, r: Rect) {
    set_position(pid, id, (r.x, r.y));
    set_size(pid, id, (r.w, r.h));
    set_position(pid, id, (r.x, r.y));
}

/// 最小化されているウインドウの CGWindowID。AX で引けなければ空。
pub(super) fn minimized(pid: i32) -> Vec<u32> {
    let Some(app) = application(pid) else {
        return Vec::new();
    };
    let Some(list) = copy(&app, c"AXWindows") else {
        return Vec::new();
    };
    let Some(list) = list.downcast_ref::<CFArray>() else {
        return Vec::new();
    };
    (0..list.count())
        .filter_map(|i| {
            // SAFETY: 範囲内の要素。配列が生きている間だけ借りる。
            let p = NonNull::new(unsafe { list.value_at_index(i) } as *mut CFType)?;
            let w = unsafe { p.as_ref() };
            is_minimized(w).then(|| id_of(w)).flatten()
        })
        .collect()
}

/// 最小化を戻す。AX が使えなければ `None`、AX のウインドウの一覧に載っていなければ `Some(false)`、
/// 載っていれば `Some(true)`（最小化していなくても）。
pub(super) fn unminimize(pid: i32, id: u32) -> Option<bool> {
    let app = application(pid)?;
    get_window()?;
    let Some(w) = find(&app, id) else {
        return Some(false);
    };
    if is_minimized(&w) {
        set_minimized(&w, false);
    }
    Some(true)
}

fn set_minimized(window: &CFType, minimized: bool) {
    let name = cf(c"AXMinimized");
    // SAFETY: CFBoolean は CFType として渡せる。
    unsafe {
        AXUIElementSetAttributeValue(
            window,
            &*name,
            CFBoolean::new(minimized) as *const CFBoolean as *const CFType,
        )
    };
}

/// 窓を最小化から戻して、アプリの中で最前面にする。窓を引けたら `true`。
pub(super) fn raise(pid: i32, id: u32) -> bool {
    let Some(app) = application(pid) else {
        return false;
    };
    let Some(w) = find(&app, id) else {
        return false;
    };
    if is_minimized(&w) {
        set_minimized(&w, false);
    }
    let action = cf(c"AXRaise");
    unsafe { AXUIElementPerformAction(&*w, &*action) == 0 }
}

/// アプリのフォーカスが `id` の窓にあるか。AX で窓を引けないなど判定できないときは `None`。
pub(super) fn is_focused(pid: i32, id: u32) -> Option<bool> {
    let app = application(pid)?;
    find(&app, id)?;
    let focused = copy(&app, c"AXFocusedWindow")?;
    Some(id_of(&focused)? == id)
}

/// システム全体でフォーカスのあるアプリのプロセス。引けなければ `None`。
pub(super) fn focused_application() -> Option<i32> {
    if !crate::accessibility_trusted() {
        return None;
    }
    // SAFETY: Create 規則で +1。
    let system = NonNull::new(unsafe { AXUIElementCreateSystemWide() } as *mut CFType)
        .map(|p| unsafe { CFRetained::from_raw(p) })?;
    set_global_timeout();
    let app = copy(&system, c"AXFocusedApplication")?;
    let mut pid = 0i32;
    // SAFETY: AXUIElement を渡し、出力は有効な i32 へ。
    (unsafe { AXUIElementGetPid(&*app, &mut pid) } == 0).then_some(pid)
}

/// アプリのフォーカスがある窓の CGWindowID。引けなければ `None`。
pub(super) fn focused_window(pid: i32) -> Option<u32> {
    let app = application(pid)?;
    let w = copy(&app, c"AXFocusedWindow")?;
    id_of(&w)
}
