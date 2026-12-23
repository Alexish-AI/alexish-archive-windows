// Operations started from the UI are registered on the server under this id.
// The single global operation center polls them; components never own timers,
// percentages or ETA calculations.
export async function showOperation(api, path, body, status, signal) {
    const id = crypto.randomUUID();
    const separator = path.includes('?') ? '&' : '?';
    return api(path + separator + 'operation=' + id, body, { signal });
}
