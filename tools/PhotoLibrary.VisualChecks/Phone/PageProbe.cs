using System.Text.Json;
using Microsoft.Playwright;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// Measures a page for the layout rules (check 3.R and 3.R-web): one script runs in the page and gives back every box that a person reads
/// or taps, the window size, the scroll place and a few numbers about the top space. The script only READS (it changes nothing on the
/// page). Reading the answer is plain C# (<see cref="Parse"/>, tested).
/// </summary>
public static class PageProbeScript
{
    /// <summary>The script. Its answer is a JSON text (one string), so that Playwright hands over exactly what the page said.</summary>
    public const string Script = """
        () => {
          const vw = window.innerWidth, vh = window.innerHeight;
          const doc = document.documentElement;
          const dialog = [...document.querySelectorAll('dialog[open]')].pop() || null;
          const viewer = document.querySelector('[data-testid=viewer]');
          const layerEl = dialog || viewer || document.body;
          const layer = dialog ? 'dialog' : (viewer ? 'viewer' : 'page');

          const interactive = 'button, a[href], input:not([type=hidden]), select, textarea, [role=tab], video[controls]';
          const items = [];
          const idOf = new Map();
          const elementOf = []; // item id -> its element (gate 3.9c: the look-up by idOf could come back empty and crash)
          const hidden = (el) => {
            let opacity = 1;
            for (let e = el; e && e !== document.documentElement; e = e.parentElement) {
              const cs = getComputedStyle(e);
              if (cs.display === 'none' || cs.visibility === 'hidden') return true;
              opacity *= parseFloat(cs.opacity);
              if (e.hasAttribute('hidden')) return true;
              // Inside a closed <details> only the summary is drawn, but the WebView still gives the rest a box (3.R on the tablet sizes, 2027-01-01).
              if (e.parentElement && e.parentElement.tagName === 'DETAILS' && !e.parentElement.open && e.tagName !== 'SUMMARY') return true;
              // The number in the selection bar is hidden from screen readers only (they get their own copy, .only-read): people see it, so it is measured.
              if (e.getAttribute('aria-hidden') === 'true' && !e.matches('[data-testid=selection-count]')) return true;
              if (cs.clipPath === 'inset(50%)') return true; // text only for screen readers: nothing of it is drawn
            }
            return opacity < 0.05;
          };
          const nameOf = (el) => el.getAttribute('data-testid') || el.id || (el.tagName.toLowerCase() + (el.classList.length ? '.' + el.classList[0] : ''));
          const describe = (el) => el ? (el.getAttribute('data-testid') || (el.tagName.toLowerCase() + (el.classList.length ? '.' + el.classList[0] : ''))) : '';
          const clipOf = (el) => {
            // The area that parents which HIDE what lies outside let through (overflow hidden / clip). Scroll boxes do not count.
            let l = -1e9, t = -1e9, r = 1e9, b = 1e9, who = '';
            for (let e = el.parentElement; e && e !== document.body && e !== document.documentElement; e = e.parentElement) {
              const cs = getComputedStyle(e);
              const hx = cs.overflowX === 'hidden' || cs.overflowX === 'clip';
              const hy = cs.overflowY === 'hidden' || cs.overflowY === 'clip';
              if (hx || hy) {
                const rr = e.getBoundingClientRect();
                if (hx) { l = Math.max(l, rr.left); r = Math.min(r, rr.right); }
                if (hy) { t = Math.max(t, rr.top); b = Math.min(b, rr.bottom); }
                who = who || describe(e);
              }
            }
            return { l, t, r, b, who };
          };
          const scrollerParent = (el) => {
            for (let e = el.parentElement; e && e !== document.body && e !== document.documentElement; e = e.parentElement) {
              const cs = getComputedStyle(e);
              if ((cs.overflowY === 'auto' || cs.overflowY === 'scroll') && e.scrollHeight > e.clientHeight + 1) return e;
            }
            return null;
          };

          // The field the keyboard types into, and the button that sends its form (rule R6, task 3.Rc-1).
          const active = document.activeElement;
          const focusedField = active && active.matches('input, textarea, select') ? active : null;
          const submitOfFocused = focusedField && focusedField.form
            ? (focusedField.form.querySelector('button[type=submit], input[type=submit]') || focusedField.form.querySelector('button:not([type=button])'))
            : null;

          const candidates = [...layerEl.querySelectorAll('*')].concat(layerEl === document.body ? [] : [layerEl]);
          const textOwn = (el) => [...el.childNodes].filter(n => n.nodeType === 3).map(n => n.textContent).join('').replace(/\s+/g, ' ').trim();

          for (const el of candidates) {
            const isInteractive = el.matches(interactive);
            const own = textOwn(el);
            const isCell = el.matches('[data-testid=cell], [data-testid=cell-video], [data-testid=cell-video-poster], [data-testid=cell-empty], [data-testid=trash-cell], [data-testid=trash-cell-video], [data-testid=trash-cell-video-poster], [data-testid=trash-cell-empty]');
            if (!isInteractive && !isCell && own.length === 0) continue;
            if (!isInteractive && !isCell && el.closest(interactive)) continue;        // a part of a button / link: the button is the box
            if (!isInteractive && !isCell && el.closest('[data-testid=cell], [data-testid=trash-cell]')) continue;
            if (el.tagName === 'SCRIPT' || el.tagName === 'STYLE' || el.tagName === 'TITLE' || el.closest('#blazor-error-ui')) continue;
            if (el.closest('dialog:not([open])')) continue;
            if (layer !== 'dialog' && el.closest('dialog[open]')) continue;
            if (hidden(el)) continue;

            let target = el;
            if (el.matches('input[type=radio], input[type=checkbox]')) { target = el.closest('label') || (el.labels && el.labels[0]) || el; }
            const rect = target.getBoundingClientRect();
            if (rect.width < 1 || rect.height < 1) continue;

            // Not on the screen at all (a neighbour slide, a box scrolled out of a scroll area): not measured.
            const scroller = scrollerParent(el);
            const sr = scroller ? scroller.getBoundingClientRect() : null;
            if (sr && (rect.bottom <= sr.top || rect.top >= sr.bottom)) continue;
            const clip = clipOf(el);
            if (rect.right <= clip.l || rect.left >= clip.r || rect.bottom <= clip.t || rect.top >= clip.b) continue;

            let kind = 'Text';
            if (isCell) kind = 'Cell';
            else if (el.matches('video')) kind = 'Video';
            else if (el.matches('[role=tab], .bottom-tab')) kind = 'Tab';
            else if (el.matches('button')) kind = 'Button';
            else if (el.matches('a[href]')) kind = el.closest('nav, .bottom-bar') ? 'Tab' : 'Link';
            else if (el.matches('input, select, textarea')) kind = 'Field';

            // Cut? 1) the text lies outside what its hiding parents let through, 2) the element hides its own overflow,
            // 3) the text is taller than its own box.
            let cut = false, how = '', ellipsis = false;
            const cs = getComputedStyle(el);
            if (kind !== 'Cell' && kind !== 'Video' && kind !== 'Field') {
              const range = document.createRange();
              range.selectNodeContents(el);
              const tr = range.getBoundingClientRect();
              const hasText = (el.innerText || '').trim().length > 0 && tr.width > 0 && tr.height > 0;
              if (hasText) {
                const hideX = cs.overflowX === 'hidden' || cs.overflowX === 'clip';
                const hideY = cs.overflowY === 'hidden' || cs.overflowY === 'clip';
                // An element that hides its OWN overflow shows only the part inside its box (with "..." when text-overflow is ellipsis):
                // the text range is then compared with the parents only as far as the element's box reaches. Before 3.Rc-1 a viewer title
                // that ends in "..." on purpose was reported as cut by the viewer.
                const tl = hideX ? Math.max(tr.left, rect.left) : tr.left, trr = hideX ? Math.min(tr.right, rect.right) : tr.right;
                // Up and down, a box that scrolls on purpose is no cut: the person scrolls to the rest (task 5.4g). Sideways it still is.
                const scrollBox = cs.overflowY === 'auto' || cs.overflowY === 'scroll' ? rect : sr;
                const tt = hideY ? Math.max(tr.top, rect.top) : tr.top, tb = hideY ? Math.min(tr.bottom, rect.bottom) : tr.bottom;
                const shownTop = scrollBox ? Math.max(tt, scrollBox.top) : tt, shownBottom = scrollBox ? Math.min(tb, scrollBox.bottom) : tb;
                if (trr > clip.r + 1 || tl < clip.l - 1 || shownBottom > clip.b + 1 || shownTop < clip.t - 1) {
                  cut = true; how = 'the text reaches ' + Math.round(tl) + '-' + Math.round(trr) + ' x ' + Math.round(tt) + '-' + Math.round(tb) + ' but ' + (clip.who || 'a parent') + ' only shows ' + Math.round(clip.l) + '-' + Math.round(clip.r) + ' x ' + Math.round(clip.t) + '-' + Math.round(clip.b);
                }
                if (cs.textOverflow === 'ellipsis' && el.scrollWidth > el.clientWidth + 1) { ellipsis = true; }
                else if (hideX && el.scrollWidth > el.clientWidth + 1) { cut = true; how = 'the text is ' + el.scrollWidth + ' wide but the box is ' + el.clientWidth; }
                if (hideY && el.scrollHeight > el.clientHeight + 1) { cut = true; how = 'the text is ' + el.scrollHeight + ' high but the box is ' + el.clientHeight; }
                const scrollsY = cs.overflowY === 'auto' || cs.overflowY === 'scroll'; // a box that scrolls on purpose (the question's message) is not cut
                if (!cut && !ellipsis && !scrollsY && tr.height > rect.height + 2) { cut = true; how = 'the text is ' + Math.round(tr.height) + ' high but its box is ' + Math.round(rect.height); }
              }
            }

            // Fixed: this box, or a parent of it, stays in place while the page scrolls (a bar). Scrolled content that passes
            // behind a fixed bar is normal; what matters is the end of the page (the last-item rule).
            const fixedAncestor = (e) => { for (; e && e !== document.body; e = e.parentElement) { const p = getComputedStyle(e).position; if (p === 'fixed' || p === 'sticky') return true; } return false; };
            const isFixed = fixedAncestor(el);

            // Covered: the thing a tap on the middle would hit (only for what can be tapped, and only when the middle is on the screen).
            let coveredBy = '';
            if (kind === 'Button' || kind === 'Tab' || kind === 'Link' || kind === 'Field' || kind === 'Cell') {
              const cx = Math.min(Math.max(rect.left + rect.width / 2, 0), vw - 1), cy = rect.top + rect.height / 2;
              if (cy > 0 && cy < vh && cx > 0 && cx < vw && rect.left + rect.width / 2 > 0 && rect.left + rect.width / 2 < vw) {
                const hit = document.elementFromPoint(cx, cy);
                if (hit && hit !== target && !target.contains(hit) && !hit.contains(target) && (isFixed || !fixedAncestor(hit))) coveredBy = describe(hit);
              }
            }

            const id = items.length;
            idOf.set(el, id);
            elementOf[id] = el;
            // A radio / checkbox is measured as its label: the label's own text is a child of that box, not an overlap. When the label was
            // already measured as an item of its own (its text is right in the label, like "Set a limit" of the setup wizard's step 3), it
            // keeps its id and the checkbox is a box inside it; before gate 3.9c the label's id was overwritten here, its item lost its
            // element, and the script crashed ("Cannot read properties of undefined (reading '0')").
            if (target !== el && !idOf.has(target)) idOf.set(target, id);
            let ancestors = [];
            for (let e = el.parentElement; e; e = e.parentElement) { if (idOf.has(e)) ancestors.push(idOf.get(e)); }
            // A line that is half scrolled out of its scroll box is only as high as the part that is drawn. Buttons keep their full size (rule R7).
            const drawn = sr && kind === 'Text' ? { top: Math.max(rect.top, sr.top), bottom: Math.min(rect.bottom, sr.bottom) } : rect;
            const rawText = (el.innerText || el.value || el.getAttribute('aria-label') || '').trim().replace(/\s+/g, ' ');
            items.push({ id, kind, name: nameOf(el), text: rawText.slice(0, 80),
              left: rect.left, top: drawn.top, right: rect.right, bottom: drawn.bottom, ancestors,
              own: !(el.matches('video')), cut, how, ellipsis, coveredBy, fixed: isFixed,
              focused: el === focusedField, submitOfFocused: el === submitOfFocused });
          }

          // The open question dialog (rule R9, task 3.Rc-1): its box, its content against its room, and what of it is out of sight
          // (cut by the window, or scrolled out of the dialog: such boxes are left out of the list above, so they are named here).
          let dialogInfo = null;
          if (dialog) {
            const dr = dialog.getBoundingClientRect();
            const outOfSight = [];
            for (const part of dialog.querySelectorAll('h1, h2, h3, p, button, label, input')) {
              if (hidden(part)) continue;
              const r = part.getBoundingClientRect();
              if (r.width < 1 || r.height < 1) continue;
              const inWindow = r.top >= -1 && r.bottom <= vh + 1 && r.left >= -1 && r.right <= vw + 1;
              const inDialog = r.top >= dr.top + dialog.clientTop - 1 && r.bottom <= dr.top + dialog.clientTop + dialog.clientHeight + 1;
              if (!inWindow || !inDialog) {
                const words = (part.innerText || part.value || '').trim().replace(/\s+/g, ' ').slice(0, 40);
                outOfSight.push(describe(part) + (words ? ' "' + words + '"' : ''));
              }
            }
            dialogInfo = { top: dr.top, bottom: dr.bottom, scrollHeight: dialog.scrollHeight, clientHeight: dialog.clientHeight, outOfSight };
          }

          // The bottom bar, and where the content of the page ends above it.
          const bar = document.querySelector('[data-testid=bottom-bar]');
          const barTop = bar && getComputedStyle(bar).display !== 'none' ? bar.getBoundingClientRect().top : 0;
          let contentBottom = 0;
          for (const it of items) {
            const el = elementOf[it.id];
            if (bar && bar.contains(el)) continue;
            let fixed = false;
            for (let e = el; e && e !== document.body; e = e.parentElement) { const p = getComputedStyle(e).position; if (p === 'fixed' || p === 'sticky') { fixed = true; break; } }
            if (!fixed) contentBottom = Math.max(contentBottom, it.bottom);
          }

          // The top space: what the page APPLIES of env(safe-area-inset-*) (its own --safe-* names; the app sets them to 0, the WebView still reports 40 dp while a docked keyboard is open), the old status-bar-safe-area element, and where #app starts.
          const probe = document.createElement('div');
          probe.style.cssText = 'position:absolute;visibility:hidden;left:0;top:0;padding:var(--safe-top, env(safe-area-inset-top)) var(--safe-right, env(safe-area-inset-right)) var(--safe-bottom, env(safe-area-inset-bottom)) var(--safe-left, env(safe-area-inset-left))';
          document.body.appendChild(probe);
          const pcs = getComputedStyle(probe);
          const env = [parseFloat(pcs.paddingTop) || 0, parseFloat(pcs.paddingBottom) || 0, parseFloat(pcs.paddingLeft) || 0, parseFloat(pcs.paddingRight) || 0];
          probe.remove();
          const band = document.querySelector('.status-bar-safe-area');
          const app = document.getElementById('app');
          const videos = document.querySelectorAll('video[controls]').length;
          const ref = document.createElement('span');
          ref.style.cssText = 'position:absolute;visibility:hidden;left:0;top:0;font:16px sans-serif;line-height:normal;white-space:nowrap';
          ref.textContent = 'Mg';
          document.body.appendChild(ref);
          const refHeight = ref.getBoundingClientRect().height;
          ref.remove();

          return JSON.stringify({
            viewportWidth: vw, viewportHeight: vh, scrollWidth: doc.scrollWidth, clientWidth: doc.clientWidth,
            scrollY: window.scrollY, maxScrollY: Math.max(0, doc.scrollHeight - vh),
            pixelRatio: window.devicePixelRatio, htmlFontPx: parseFloat(getComputedStyle(doc).fontSize) || 16, layer, viewerOpen: !!viewer,
            boxes: items, bottomBarTop: barTop, contentBottom,
            envTop: env[0], envBottom: env[1], envLeft: env[2], envRight: env[3],
            safeBandHeight: band ? band.getBoundingClientRect().height : 0, appTop: app ? app.getBoundingClientRect().top + window.scrollY : 0,
            bodyBackground: getComputedStyle(document.body).backgroundColor, videoControls: videos, refTextHeight: refHeight,
            dialog: dialogInfo, hasFocusedField: focusedField !== null
          });
        }
        """;

    /// <summary>Reads the JSON text the script gave back.</summary>
    public static PageProbe Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        double D(string name) => root.GetProperty(name).GetDouble();

        var boxes = new List<PageBox>();
        foreach (var item in root.GetProperty("boxes").EnumerateArray())
        {
            var kind = Enum.Parse<BoxKind>(item.GetProperty("kind").GetString()!);
            var ancestors = item.GetProperty("ancestors").EnumerateArray().Select(a => a.GetInt32()).ToList();
            boxes.Add(new PageBox(
                item.GetProperty("id").GetInt32(), kind, item.GetProperty("name").GetString() ?? "", item.GetProperty("text").GetString() ?? "",
                item.GetProperty("left").GetDouble(), item.GetProperty("top").GetDouble(), item.GetProperty("right").GetDouble(), item.GetProperty("bottom").GetDouble(),
                ancestors, item.GetProperty("own").GetBoolean(), item.GetProperty("cut").GetBoolean(), item.GetProperty("how").GetString() ?? "",
                item.GetProperty("ellipsis").GetBoolean(), item.GetProperty("coveredBy").GetString() ?? "",
                item.TryGetProperty("fixed", out var fixedBox) && fixedBox.GetBoolean(),
                item.TryGetProperty("focused", out var focused) && focused.GetBoolean(),
                item.TryGetProperty("submitOfFocused", out var submit) && submit.GetBoolean()));
        }

        DialogBox? dialog = null;
        if (root.TryGetProperty("dialog", out var dialogElement) && dialogElement.ValueKind == JsonValueKind.Object)
        {
            dialog = new DialogBox(
                dialogElement.GetProperty("top").GetDouble(), dialogElement.GetProperty("bottom").GetDouble(),
                dialogElement.GetProperty("scrollHeight").GetDouble(), dialogElement.GetProperty("clientHeight").GetDouble(),
                dialogElement.GetProperty("outOfSight").EnumerateArray().Select(part => part.GetString() ?? "").ToList());
        }

        return new PageProbe(
            D("viewportWidth"), D("viewportHeight"), D("scrollWidth"), D("clientWidth"), D("scrollY"), D("maxScrollY"),
            D("pixelRatio"), D("htmlFontPx"), root.GetProperty("layer").GetString() ?? "page", boxes,
            D("bottomBarTop"), D("contentBottom"), D("envTop"), D("envBottom"), D("envLeft"), D("envRight"),
            D("safeBandHeight"), D("appTop"), root.GetProperty("bodyBackground").GetString() ?? "", (int)D("videoControls"),
            root.TryGetProperty("refTextHeight", out var refText) ? refText.GetDouble() : 0,
            dialog,
            root.TryGetProperty("hasFocusedField", out var hasFocused) && hasFocused.GetBoolean(),
            root.TryGetProperty("viewerOpen", out var viewerOpen) && viewerOpen.GetBoolean());
    }

    /// <summary>Runs the script in a page and reads the answer.</summary>
    public static async Task<PageProbe> MeasureAsync(IPage page) =>
        Parse(await page.EvaluateAsync<string>(Script));

    /// <summary>Scrolls to the end of the page (until it stops growing: a grid loads more as you go). Gives back whether it stood still at the end.</summary>
    public static async Task<bool> ScrollToEndAsync(IPage page, int settleMs = 350)
    {
        var last = -1.0;
        for (var i = 0; i < 40; i++)
        {
            var height = await page.EvaluateAsync<double>("() => { window.scrollTo(0, document.documentElement.scrollHeight); return document.documentElement.scrollHeight; }");
            await Task.Delay(settleMs);
            if (Math.Abs(height - last) < 1)
            {
                return true;
            }

            last = height;
        }

        return false;
    }

    public static Task ScrollToTopAsync(IPage page) => page.EvaluateAsync("() => window.scrollTo(0, 0)");
}
