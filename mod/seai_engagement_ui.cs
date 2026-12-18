// Engagement choices use the existing general-order menu. Engine assigns numbers.
// No action-map changes, clearGeneralOrders, movement, targeting, or firing here.
// Parent supplies monotonically increasing numeric tokens for this script lifetime.
// Dynamic menu text/callback delivery still requires validation in the game.
function SEAIEngageUI::clearStatus()
{
   if (!$SEAIEngageUI::statusVisible) return;
   $SEAIEngageUI::statusVisible = false;
   removeGeneralOrder($SEAIEngageUI::statusLabel);
}

function SEAIEngageUI::setStatus(%state)
{
   if (%state != "active" && %state != "lost" && %state != "off") return;
   // Link state remains in telemetry; the command popup is for player choices.
   // Remove a legacy status entry if this script is refreshed in place.
   SEAIEngageUI::clearStatus();
}

function SEAIEngageUI::clearLinkWarning()
{
   if (!$SEAIEngageUI::linkWarning)
      return;
   $SEAIEngageUI::linkWarning = false;
   removeGeneralOrder("SEAI: Restore normal squad fire");
}

function SEAIEngageUI::linkWarning(%epoch)
{
   SEAIEngageUI::clearLinkWarning();
   $SEAIEngageUI::linkWarning = true;
   addGeneralOrder("SEAI: Restore normal squad fire", "SEAIEngage::restoreNormal(" @ (%epoch * 1) @ ");");
   say($SEAIHA3::player, 0, "SEAI: Sensor link lost. Automatic squad fire is held. Use Attack My Target, or choose Restore normal squad fire in the command menu to disable sensor coordination.");
   forceCommandPopup();
}

function SEAIEngageUI::show(%token, %count, %direction)
{
   return SEAIEngageUI::showCounts(%token, %count, %count, %direction);
}

function SEAIEngageUI::showCounts(%token, %count, %observed, %direction)
{
   return SEAIEngageUI::showRequest(%token, %count, %observed, %direction, false);
}

function SEAIEngageUI::showEarly(%token, %count, %observed, %direction)
{
   return SEAIEngageUI::showRequest(%token, %count, %observed, %direction, true);
}

function SEAIEngageUI::showRequest(%token, %count, %observed, %direction, %early)
{
   // Arithmetic normalization keeps caller text out of scheduled command strings.
   %token = %token * 1;
   %count = %count * 1;
   %observed = %observed * 1;
   if (%token <= 0 || %token > 10000000 || %token <= $SEAIEngageUI::lastToken)
      return false;
   if (%count < 1 || %count > 64 || %observed < %count || %observed > 64)
      return false;
   %integerCount = 1;
   while (%integerCount < %count)
      %integerCount++;
   if (%integerCount != %count)
      return false;
   while (%integerCount < %observed)
      %integerCount++;
   if (%integerCount != %observed)
      return false;
   if (%direction != "N" && %direction != "NE" && %direction != "E" &&
       %direction != "SE" && %direction != "S" && %direction != "SW" &&
       %direction != "W" && %direction != "NW" && %direction != "unknown")
      return false;

   SEAIEngageUI::close();
   $SEAIEngageUI::lastToken = %token;
   $SEAIEngageUI::token = %token;
   $SEAIEngageUI::yesLabel = "SEAI: Engage " @ %count @ " " @ %direction;
   $SEAIEngageUI::noLabel = "SEAI: Do not engage " @ %count @ " " @ %direction;
   if (%early)
   {
      $SEAIEngageUI::yesLabel = "SEAI: Engage now " @ %count @ " " @ %direction;
      $SEAIEngageUI::noLabel = "SEAI: Self-defense only " @ %count @ " " @ %direction;
   }
   if (%observed > %count)
   {
      $SEAIEngageUI::yesLabel = $SEAIEngageUI::yesLabel @ " (" @ %observed @ " seen)";
      $SEAIEngageUI::noLabel = $SEAIEngageUI::noLabel @ " (" @ %observed @ " seen)";
   }
   $SEAIEngageUI::active = true;
   addGeneralOrder($SEAIEngageUI::yesLabel, "SEAIEngageUI::choice(" @ %token @ ", true);");
   addGeneralOrder($SEAIEngageUI::noLabel, "SEAIEngageUI::choice(" @ %token @ ", false);");
   if (%early)
      say($SEAIHA3::player, 0, "SEAI: " @ %count @ " hostiles approaching from " @ %direction @
         " (" @ %observed @ " detected). Engage now? Yes orders an immediate attack on fresh detected approaching threats. No reply in 15 seconds means self-defense only.");
   else
      say($SEAIHA3::player, 0, "SEAI: " @ %observed @ " detected hostiles " @ %direction @
       "; " @ %count @ " new confirmed threats. Allow automatic engagement for this battle? Reinforcements will not ask again. Permission resets after 20 quiet seconds. No reply in 15 seconds means self-defense only.");
   SEAIEngageUI::present(%token, 0);
   schedule("SEAIEngageUI::expire(" @ %token @ ");", 15);
   return true;
}

function SEAIEngageUI::present(%token, %attempt)
{
   if (!$SEAIEngageUI::active || %token != $SEAIEngageUI::token ||
       %attempt < 0 || %attempt > 3)
      return;
   // Native forceCommandPopup can silently do nothing if its HUD is not ready.
   // The HA4 failure recorded InCommandMenu=True even though the player saw
   // no prompt. That flag is not a display acknowledgement. Re-present this
   // same token at bounded intervals; answering or a direct order cancels it.
   forceCommandPopup();
   SEAI::log("action=engagement_popup_attempt token=" @ %token @ " attempt=" @ %attempt @
      " native_menu=" @ $Client::InCommandMenu);
   if (%attempt == 0)
      schedule("SEAIEngageUI::present(" @ %token @ ", 1);", 0.5);
   if (%attempt == 1)
      schedule("SEAIEngageUI::present(" @ %token @ ", 2);", 1);
   if (%attempt == 2)
      schedule("SEAIEngageUI::present(" @ %token @ ", 3);", 3);
   if (%attempt == 3)
      say($SEAIHA3::player, 0, "SEAI: Engagement permission is still pending. Use the SEAI permission choices in the command menu. Squadmates may already return fire against confirmed attackers.");
}

function SEAIEngageUI::close()
{
   if (!$SEAIEngageUI::active)
      return;
   // Invalidate first; menu removal and parent callbacks cannot reuse this prompt.
   $SEAIEngageUI::active = false;
   $SEAIEngageUI::token = 0;
   removeGeneralOrder($SEAIEngageUI::yesLabel);
   removeGeneralOrder($SEAIEngageUI::noLabel);
   $SEAIEngageUI::yesLabel = "";
   $SEAIEngageUI::noLabel = "";
}

function SEAIEngageUI::expire(%token)
{
   if (!$SEAIEngageUI::active || %token != $SEAIEngageUI::token)
      return;
   SEAI::log("action=engagement_timeout token=" @ %token @ " policy=self_defense_only");
   SEAIEngageUI::choice(%token, false);
}

function SEAIEngageUI::choice(%token, %yes)
{
   if (!$SEAIEngageUI::active || %token != $SEAIEngageUI::token)
      return false;
   if (%yes != true && %yes != false)
      return false;
   SEAIEngageUI::close();
   SEAIEngage::answer(%token, %yes);
   return true;
}
