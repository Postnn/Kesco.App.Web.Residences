// Клиент V3 читает cookie через unescape после закрытия модального окна.
window.residenceLegacy = {
    acquire() {
        this.address = location.href;
        if (!navigator.locks || !window.opener) return;
        navigator.locks.request("residences-v3-result", { ifAvailable: true }, lock => {
            if (!lock) return;
            this.owner = window.opener;
            return new Promise(resolve => window.addEventListener("pagehide", () => {
                this.owner = null;
                resolve();
            }, { once: true }));
        });
    },
    finish(value) {
        if (value === null) {
            window.close();
            return true;
        }
        if (this.address !== location.href || this.owner !== window.opener) return false;
        try {
            const owner = window.opener;
            if (!owner || owner.closed || owner.location.origin !== location.origin ||
                !document.referrer || new URL(document.referrer).origin !== location.origin) return false;
            const read = key => document.cookie.split('; ').find(x => x.startsWith(key + '='))?.slice(key.length + 1);
            if (read('DlgRez') !== '0') return false;
            if (value !== null) {
                const encoded = escape(value);
                if (encoded.length > 4000) return false;
                document.cookie = 'RetVal=' + encoded + ';path=/;SameSite=Strict';
                if (read('RetVal') !== encoded) return false;
                document.cookie = 'ParentAction=0;path=/;SameSite=Strict';
                if (read('ParentAction') !== '0') return false;
                document.cookie = 'DlgRez=1;path=/;SameSite=Strict';
                if (read('DlgRez') !== '1') return false;
            }
            window.close();
            return true;
        } catch { return false; }
    }
};

const residenceKeys = new Map(Array.from(new URLSearchParams(location.search), ([k,v]) => [k.toLowerCase(),v]));
if (["1","2","3"].includes(residenceKeys.get("return")) &&
    !["requestid","callbackurl","mvc"].some(key => residenceKeys.has(key)))
    window.residenceLegacy.acquire();
