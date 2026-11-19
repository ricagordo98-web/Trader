export function scrollToSelector(selector) {
    const element = document.querySelector(selector);

    if (element) {
        element.scrollIntoView({ behavior: 'smooth', block: 'center' });
    }
}

export function scrollToBottom(selector) {
    const element = document.querySelector(selector);

    if (element) {
        element.scrollTop = element.scrollHeight;
    }
}
