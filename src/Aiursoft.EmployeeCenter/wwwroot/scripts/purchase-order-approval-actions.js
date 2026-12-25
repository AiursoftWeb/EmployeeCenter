(() => {
    "use strict";

    const form = document.getElementById("purchase-order-approval-form");
    const rejectButton = document.getElementById("purchase-order-reject");
    const confirmation = document.getElementById("purchase-order-reject-confirmed");
    if (!form || !rejectButton || !confirmation) return;

    rejectButton.addEventListener("click", () => {
        if (!window.confirm(rejectButton.dataset.rejectConfirmationMessage)) return;
        confirmation.value = "true";
        const action = document.createElement("input");
        action.type = "hidden";
        action.name = "Action";
        action.value = "Rejected";
        form.appendChild(action);
        form.requestSubmit();
    });
})();
