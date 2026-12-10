// Household invite page: the key lives in the URL fragment (#k=…), which browsers never send to the server.
(function () {
    var m = /(?:^#|&)k=([A-Za-z0-9_-]{43})(?:&|$)/.exec(location.hash || '');
    if (!m) { document.getElementById('bad').hidden = false; return; }
    var appLink = 'wafra://join?k=' + m[1];
    document.getElementById('ok').hidden = false;
    document.getElementById('open').href = appLink;
    document.getElementById('copy').addEventListener('click', function () {
        var done = function () { document.getElementById('copied').hidden = false; };
        if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(location.href).then(done, done);
        else done();
    });
    // Try to open the app straight away (works when Wafra is installed; otherwise the page stays).
    setTimeout(function () { location.href = appLink; }, 300);
})();
