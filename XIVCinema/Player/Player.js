(cmd => {
    "use strict";
    // Called only for the approved BV+part. No account controller, credentials, player URL
    // export, network hooks or calls to a third-party helper are involved.
    const key = "__xivCinemaV4";
    // Only official presentation layers. Do not expose the sender bar, contextual
    // command cards, login/report overlays, other videos or arbitrary page siblings.
    const bulletLayer=".bpx-player-row-dm-wrap,.bpx-player-adv-dm-wrap,.bpx-player-bas-dm-wrap,.bpx-player-dm-wrap";
    const now = performance.now();
    const clamp = (x,lo,hi) => Math.min(hi,Math.max(lo,x));
    const read = (fn, fallback) => { try { return fn() ?? fallback; } catch(e) { return fallback; } };
    let state = window[key];
    if (!state) {
        state = window[key] = { node:null, ended:false, blocked:false, tryPlayAt:0, playerTime:-1,
            lastMove:0, graph:null, sources:new WeakMap(), refuses:new WeakSet(), context:null };
        const css = document.createElement("style");
        const bullets="html[data-xc-project][data-xc-bullets] [data-xc-stage] :is("+bulletLayer+")";
        // Do not request OS fullscreen. Only the selected official player fills its own
        // 16:9 viewport. No sidebar, other video, personal chrome or flyout goes on the mesh.
        css.textContent =
          "html,body{margin:0!important;padding:0!important;width:100vw!important;height:100vh!important;overflow:hidden!important;background:#000!important}" +
          "[data-xc-ancestor]{transform:none!important;contain:none!important;filter:none!important;perspective:none!important;clip-path:none!important;overflow:visible!important;max-width:none!important;max-height:none!important;isolation:auto!important}" +
          "[data-xc-stage]{position:fixed!important;inset:0!important;top:0!important;left:0!important;width:100vw!important;height:100vh!important;box-sizing:border-box!important;padding:0!important;margin:0!important;min-width:0!important;min-height:0!important;max-width:none!important;max-height:none!important;z-index:2147483600!important;overflow:hidden!important;background:#000!important}" +
          "[data-xc-stage] :is(.bpx-docker-major,.bpx-player-container,.bpx-player-primary-area,.bpx-player-video-area,.bpx-player-video-perch,.bpx-player-video-wrap),[data-xc-film]{width:100%!important;height:100%!important;object-fit:contain!important;max-width:none!important;max-height:none!important;min-width:0!important;min-height:0!important}" +
          "html[data-xc-project] body,html[data-xc-project] body *:not([data-xc-film]),html[data-xc-project] body *::before,html[data-xc-project] body *::after{visibility:hidden!important;pointer-events:none!important}" +
          "html[data-xc-project] [data-xc-path]{transform:none!important;filter:none!important;contain:none!important;perspective:none!important;clip-path:none!important;overflow:visible!important;max-width:none!important;max-height:none!important}" +
          "html[data-xc-project] [data-xc-film]{position:fixed!important;inset:0!important;top:0!important;left:0!important;width:100vw!important;height:100vh!important;max-width:none!important;max-height:none!important;transform:none!important;padding:0!important;margin:0!important;visibility:visible!important;pointer-events:none!important;object-fit:contain!important;background:#000!important}" +
          "html[data-xc-project] [data-xc-stage] .bpx-player-sending-area{display:none!important}" +
          "html[data-xc-project] [data-xc-stage] .bpx-player-video-area{height:100vh!important;flex-shrink:0!important}" +
          "html[data-xc-project] [data-xc-stage] .bpx-player-dm-mask-wrap{width:100vw!important;height:100vh!important}" +
          bullets+"{visibility:visible!important;pointer-events:none!important;width:100vw!important;height:100vh!important;overflow:hidden!important;z-index:12!important}" +
          bullets+" :is(div,span,canvas,svg,svg *,img,b,i,em){visibility:visible!important;pointer-events:none!important}" +
          "html[data-xc-project] body dialog::backdrop{background:black!important}";
        (document.head || document.documentElement).appendChild(css);
        state.sheet = css;
    }
    const root = cmd.site ? (document.querySelector("#bilibili-player") ||
        document.querySelector("#playerWrap .bpx-player-container, #playerWrap .bpx-docker-major")) :
        document.getElementById("shinonome");
    const account = [...document.querySelectorAll(
        'iframe[src*="passport.bilibili.com/"],.bili-mini-mask,.bili-mini-login,.bili-mini-login-main,.bili-login-panel,.login-panel-popover,.geetest_panel,.bpx-player-login-wrap,[role="dialog"],dialog[open]'
    )].some(e => {
        const b=e.getBoundingClientRect();
        if (b.width<180 || b.height<100 || b.right<0 || b.bottom<0 || b.left>innerWidth || b.top>innerHeight) return false;
        const cs=getComputedStyle(e);
        return cs.display!=="none" && cs.opacity!=="0" &&
            (document.documentElement.hasAttribute("data-xc-project") || cs.visibility!=="hidden");
    });
    if (!root || account) {
        // Never click through a consent/verification/entitlement prompt. The user can
        // resolve account issues in the separate interactive official browser.
        if (account && state.node) read(()=>state.node.pause(),null);
        return {ready:false,safe:false,account};
    }
    if (state.root !== root) {
        if (state.root) state.root.removeAttribute("data-xc-stage");
        state.root=root;
        root.setAttribute("data-xc-stage","");
        for (let par=root.parentElement; par && par!==document.body; par=par.parentElement)
            par.setAttribute("data-xc-ancestor","");
    }
    document.documentElement.toggleAttribute("data-xc-project",!cmd.interactive);
    // Only read the official player switch. Never click it, change account preferences,
    // scrape the comment stream or synthesize comments on a real player.
    const dmCheckbox=root.querySelector('.bpx-player-dm-switch input.bui-danmaku-switch-input[type="checkbox"]');
    const dmOff=dmCheckbox?.checked===false && !dmCheckbox.indeterminate;
    document.documentElement.toggleAttribute("data-xc-bullets",!!cmd.dm && !dmOff && !cmd.interactive);
    const choose = () => {
        const container = root.querySelector(".bpx-player-video-wrap") || root;
        const list = [...container.querySelectorAll("video,bwp-video")];
        for (const item of list.slice()) {
            const inner = item.shadowRoot?.querySelector("video");
            if (inner) list.unshift(inner);
        }
        const media = list.filter(m => Number.isFinite(m.currentTime) && typeof m.play === "function" && typeof m.pause === "function");
        return media.find(v => v.readyState>=1 && v.getBoundingClientRect().width>0) || media[0] || null;
    };
    const v = choose();
    if (state.ended && cmd.seek == null) {
        if(v && !v.paused) read(() => v.pause(),null);
        return {ready:true, ended:true, seconds:state.endAt, duration:state.endAt, advancing:false, blocked:false, audio:0, rate:1, safe:false};
    }
    if (!v) return {ready:false,safe:false};
    const film = v.getRootNode()?.host || v;
    if (state.film !== film) {
        state.film?.removeAttribute("data-xc-film");
        state.film=film;
        film.setAttribute("data-xc-film","");
        for(let par=film.parentElement;par && par!==root;par=par.parentElement)par.setAttribute("data-xc-path","");
    }
    const duration = v.duration;
    if (!Number.isFinite(v.currentTime) || !Number.isFinite(duration) || duration<=0 || v.readyState===0)
        return {ready:false,safe:false,error:v.error?.code||0};
    if (state.node !== v) {
        if (state.node && !state.node.paused) read(()=>state.node.pause(),null);
        state.node=v;
        state.tryPlayAt=0;
        state.lastMove=now;
        state.quality=null;
        state.playerTime=-1;
        state.blocked=false;
        state.graph=state.sources.get(v) || null;
        v.addEventListener("ended", () => {
            if (state.node===v && Number.isFinite(v.duration) && v.duration>0) {
                state.ended=true; state.endAt=v.duration;
            }
        });
    }

    // The official media element remains the clock and the only audio source. A single
    // local Web Audio graph maps its L and R channels to two virtual speaker positions.
    // Never attach to a tainted response (Web Audio would silence it), EME, or unknown
    // custom media. A player which already owns the node keeps its native audio intact.
    const mix = cmd.mix;
    const allowedAudio = () => {
        if (!(v instanceof HTMLMediaElement) || v.mediaKeys || v.srcObject || !v.currentSrc || state.refuses.has(v)) return false;
        const local = read(()=>new URL(v.currentSrc,location.href).origin===location.origin,false);
        return local || v.currentSrc.startsWith("data:video/") || v.crossOrigin==="anonymous";
    };
    if (mix && !state.graph && allowedAudio()) {
        let source;
        try {
            const ctx=state.context || (state.context=new AudioContext({latencyHint:"interactive"}));
            if (ctx.state==="suspended") ctx.resume().catch(()=>{});
            if (ctx.state==="running") {
                const stereo=ctx.createGain();
                stereo.channelCount=2;
                stereo.channelCountMode="explicit";
                stereo.channelInterpretation="speakers"; // upmix mono to both speakers
                const split=ctx.createChannelSplitter(2);
                const merge=ctx.createChannelMerger(2);
                const tone=ctx.createBiquadFilter();
                tone.type="lowpass"; tone.Q.value=-3;
                tone.frequency.value=Math.min(mix.hz,ctx.sampleRate*.49);
                stereo.connect(split);
                const routes=[];
                for(let i=0;i<4;i++) {
                    const route=ctx.createGain();
                    route.gain.value=clamp(mix.g[i],0,1);
                    split.connect(route,i>>1); route.connect(merge,0,i&1);
                    routes.push(route.gain);
                }
                // Dry bypass when stereo is turned off: retain true L/R without a filter.
                const dry=ctx.createGain(), wet=ctx.createGain();
                dry.gain.value=0;wet.gain.value=1;
                stereo.connect(dry); merge.connect(tone);tone.connect(wet);
                const bus=ctx.createGain();
                dry.connect(bus);wet.connect(bus);
                bus.connect(ctx.destination);
                source=ctx.createMediaElementSource(v);
                source.connect(stereo);
                state.graph={ctx,source,routes,tone,wet,dry,bus};
                state.sources.set(v,state.graph);
            }
        } catch(e) {
            if (source) read(()=>source.connect(state.context.destination), null);
            state.refuses.add(v);
        }
    }
    let spatial=false;
    if (state.graph) {
        try {
            const g=state.graph, t=g.ctx.currentTime;
            if(g.ctx.state==="suspended")g.ctx.resume().catch(()=>{});
            const smooth=(p,x)=>{
                if (p.xcTarget===x) return;
                p.cancelScheduledValues(t);
                p.setTargetAtTime(x,t,.038);
                p.xcTarget=x;
            };
            if (mix) {
                for (let i=0;i<4;i++) smooth(g.routes[i],clamp(mix.g[i],0,1));
                smooth(g.tone.frequency,clamp(mix.hz,3000,g.ctx.sampleRate*.49));
            }
            smooth(g.wet.gain,mix?1:0);
            smooth(g.dry.gain,mix?0:1);
            spatial=!!mix && g.ctx.state==="running";
        } catch(e) { spatial=false; }
    }
    const volume = clamp(cmd.gain,0,1);
    const rate = clamp(cmd.rate,.93,1.07);
    try {
        if (v.loop) v.loop=false;
        if (v.controls && !cmd.interactive) v.controls=false;
        if (Math.abs(v.volume-volume)>.0005 || (volume===0 && v.volume!==0)) v.volume=volume;
        if (v.muted !== (volume===0)) v.muted=volume===0;
        if (Math.abs(v.playbackRate-rate)>.001) v.playbackRate=rate;
    } catch(e) { state.blocked=true; }
    let seekDone = cmd.seek == null;
    if (cmd.seek!=null) {
        const dest=clamp(cmd.seek,0,Math.max(0,duration-.05));
        if (state.ended || Math.abs(v.currentTime-dest)>.055) {
            try { v.currentTime=dest; state.lastMove=now; state.ended=false; }
            catch(e) { return {ready:false,error:-2}; }
        }
        seekDone=Math.abs(v.currentTime-dest)<.35;
    }
    if (v.ended) {
        state.ended=true; state.endAt=duration;
    } else if (!cmd.play && !v.paused) {
        read(()=>v.pause(),null);
    } else if (cmd.play && v.paused && now>=state.tryPlayAt) {
        state.tryPlayAt=now+1100;
        try {
            const promise=v.play();
            if (promise?.then) promise.then(()=>{state.blocked=false;},()=>{state.blocked=true;});
        } catch(e) { state.blocked=true; }
    }
    const sec=v.currentTime;
    if (Math.abs(sec-state.playerTime)>.005) state.lastMove=now;
    state.playerTime=sec;
    const advancing=cmd.play && !v.paused && !state.ended && !v.seeking && v.readyState>=2 && now-state.lastMove<850;
    const box=film.getBoundingClientRect();
    const safe=!cmd.interactive && !state.ended && state.sheet.isConnected && v.readyState>=2 && !v.seeking &&
        document.documentElement.hasAttribute("data-xc-project") &&
        getComputedStyle(document.body).visibility==="hidden" && getComputedStyle(film).visibility==="visible" &&
        box.width>=innerWidth*.95 && box.height>=innerHeight*.95 &&
        Math.abs(box.left)<innerWidth*.05 && Math.abs(box.top)<innerHeight*.05;
    const dm = safe && !!cmd.dm && !dmOff && [...root.querySelectorAll(bulletLayer)].some(el=>
        el.clientWidth>0 && el.clientHeight>0 && getComputedStyle(el).visibility==="visible");
    // Only aggregate browser playback counters. The comment compositor can run at
    // 60 Hz even on a 24 Hz film: don't present the upload rate as the film rate.
    let filmFps=-1, droppedFps=-1;
    const q=read(()=>v.getVideoPlaybackQuality(),null);
    if (q && Number.isFinite(q.totalVideoFrames) && Number.isFinite(q.droppedVideoFrames)) {
        const total=q.totalVideoFrames, lost=q.droppedVideoFrames;
        const prev=state.quality;
        if (!advancing || cmd.seek!=null) {
            state.quality=null;
            if(!cmd.play) filmFps=droppedFps=0;
        } else if (!prev || total<prev.total || lost<prev.lost || now-prev.at>2600) {
            state.quality={total,lost,at:now,filmFps:-1,droppedFps:-1};
        } else if (now-prev.at>=950) {
            const scale=1000/(now-prev.at);
            filmFps=Math.round(clamp((total-prev.total-lost+prev.lost)*scale,0,480));
            droppedFps=Math.round(clamp((lost-prev.lost)*scale,0,480));
            state.quality={total,lost,at:now,filmFps,droppedFps};
        } else ({filmFps,droppedFps}=prev);
    }
    return {ready:seekDone, seconds:sec, duration, advancing, ended:state.ended, safe, spatial, dm,
        filmFps, droppedFps, dmOff,
        blocked:state.blocked && !!v.paused, error:v.error?.code||0, audio:v.muted?0:v.volume,
        rate:v.playbackRate||rate, width:v.videoWidth||0,height:v.videoHeight||0};
})
