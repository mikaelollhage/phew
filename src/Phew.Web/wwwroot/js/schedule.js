export function firstLesson(timeline) {
    const lesson = timeline?.querySelector('.lesson');
    if (lesson) timeline.scrollTop = Math.max(0, lesson.offsetTop - 48);
}

export function showLesson(dialog) {
    dialog?.showModal();
}
