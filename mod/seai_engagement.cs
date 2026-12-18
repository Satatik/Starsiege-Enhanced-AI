// Opt-in sensor test: fresh read-only native observations arrive through a mailbox.
// No world enumeration, synthetic targeting events or saved keymap edits.
function SEAIEngage::start()
{
   SEAIThreat::loadValues();
   $SEAILane::activeSlot = 0;
   $SEAILane::nextMove = 0;
   SEAIEngageUI::close();
   SEAIEngageUI::clearLinkWarning();
   SEAIEngageUI::clearStatus();
   for (%s = 1; %s <= 3; %s++)
   {
      SEAIEngage::clearAllowed(%s);
      SEAIEngage::clearPosition(%s);
      $SEAIEngage::positionHolding[%s] = false;
      $SEAIEngage::positionTarget[%s] = 0;
      $SEAIEngage::positionRefresh[%s] = 0;
      SEAISurvival::reset(%s);
      SEAILane::reset(%s);
      SEAIEngage::resetAssignment(%s);
   }
   SEAIEngage::ownedDelete($SEAIEngage::managedSet, "SEAIEngageManaged");
   $SEAIEngage::managedSet = 0;
   $SEAIEngage::active = false;
   $SEAIEngage::disabled = false;
   $SEAIEngage::linkFault = false;
   $SEAIEngage::attemptSequence = 0;
   $SEAIEngage::attemptEcho = 0;
   $SEAIEngage::frameReject = "none";
   $SEAIEngage::previousRequest = 0;
   $SEAIEngage::previousSlot = 0;
   // Monotonic request identity is separate from the reusable fixed-size files.
   // Stock exec unlocks and frees unreferenced script contents after evaluation.
   if (!$SEAISensorMailbox::request)
      $SEAISensorMailbox::request = 0;
   if (!$SEAISensorMailbox::slot)
      $SEAISensorMailbox::slot = 0;
   $SEAIEngage::sequence = 0;
   $SEAIEngage::frame = 0;
   $SEAIEngage::lastFrame = -100;
   $SEAIEngage::count = 0;
   $SEAIEngage::earlyCount = 0;
   $SEAIEngage::pendingEarly = false;
   $SEAIEngage::observedCount = 0;
   $SEAIEngage::priority = 0;
   $SEAIEngage::priorityKey = "";
   $SEAIEngage::prioritySeen = -100;
   $SEAIEngage::prioritySince = -100;
   $SEAIEngage::challenger = "";
   $SEAIEngage::challengerSince = 0;
   $SEAIEngage::pending = 0;
   $SEAIEngage::sessionDecision = 0;
   $SEAIEngage::defending = false;
   $SEAIEngage::battle = 1;
   $SEAIEngage::quietSince = -1;
   $SEAIEngage::quietSeconds = 20;
   $SEAIEngage::lastIncoming = -100;
   $SEAIEngage::combatObserved = false;
   $SEAIEngage::nextDiagnostic = 0;
   $SEAIEngage::received = 0;
   $SEAIEngage::objectRejected = 0;
   $SEAIEngage::targetRejected = 0;
   $SEAIEngage::waiting = 0;
   $SEAIEngage::epoch++;
   $SEAIEngage::challenge = getDate(1) @ "_" @ $SEAIEngage::epoch;
   $SEAIEngage::cleanup = $SEAIHA3::cleanupGroup;
   for (%s = 1; %s <= 3; %s++)
   {
      $SEAIEngage::assigned[%s] = 0;
      $SEAIEngage::lastEligible[%s] = -100;
      $SEAIEngage::allowed[%s] = 0;
   }
}

function SEAIEngage::ownedDelete(%id, %name)
{
   if (%id > 0 && isObject(%id) && isObject($SEAIEngage::cleanup) &&
       getObjectId("MissionCleanup") == $SEAIEngage::cleanup && getObjectId(%name) == %id)
      deleteObject(%id);
}

function SEAIEngage::newSet(%name)
{
   if (getObjectId(%name) > 0 || !SEAIHA3::validContext())
      return 0;
   newObject(%name, "SimSet");
   %id = getObjectId(%name);
   if (%id > 0)
      addToSet($SEAIEngage::cleanup, %id);
   return %id;
}

function SEAIEngage::clearAllowed(%s)
{
   SEAIEngage::ownedDelete($SEAIEngage::allowed[%s], "SEAIEngageAllowed" @ %s);
   $SEAIEngage::allowed[%s] = 0;
}

function SEAIEngage::clearPosition(%s)
{
   SEAIEngage::ownedDelete($SEAIEngage::positionSet[%s], "SEAIPositionHold" @ %s);
   $SEAIEngage::positionSet[%s] = 0;
}

function SEAIEngage::managed(%s)
{
   // Every explicit movement/combat command transfers this mate back to stock.
   return SEAIWorld::valid(%s) && $SEAI::mode[%s] == "auto";
}

function SEAIEngage::rebuildManaged()
{
   SEAIEngage::ownedDelete($SEAIEngage::managedSet, "SEAIEngageManaged");
   $SEAIEngage::managedSet = SEAIEngage::newSet("SEAIEngageManaged");
   if ($SEAIEngage::managedSet <= 0)
      return false;
   for (%s = 1; %s <= 3; %s++)
      if (SEAIEngage::managed(%s))
         addToSet($SEAIEngage::managedSet, $SEAI::id[%s]);
   return true;
}

function SEAIEngage::stop()
{
   SEAIEngageUI::close();
   SEAIEngageUI::clearLinkWarning();
   SEAIEngageUI::clearStatus();
   $SEAIEngage::pending = 0;
   for (%s = 1; %s <= 3; %s++)
   {
      SEAILane::cancel(%s, "controller_stop", true);
      SEAIEngage::clearAllowed(%s);
      SEAIEngage::clearPosition(%s);
      $SEAIEngage::positionHolding[%s] = false;
      SEAISurvival::reset(%s);
   }
   // MissionCleanup removes the guard set on mission end. Keep it fail-closed
   // while the same mission is still alive; never release fire on bridge loss.
   $SEAIEngage::active = false;
   $SEAIEngage::linkFault = false;
}

function SEAIEngage::restoreNormal(%epoch)
{
   // Only an explicit current warning choice may release the consent guard.
   if (!$SEAI::active || !$SEAIEngage::active || !$SEAIEngage::linkFault ||
       %epoch != $SEAIEngage::epoch || !SEAIHA3::validContext())
      return false;
   SEAIEngage::stop();
   SEAIEngage::ownedDelete($SEAIEngage::managedSet, "SEAIEngageManaged");
   $SEAIEngage::managedSet = 0;
   $SEAIEngage::disabled = true;
   $SEAIEngage::linkFault = false;
   SEAIEngageUI::setStatus("off");
   SEAI::log("action=engagement_disabled reason=user_restore_normal");
   say($SEAIHA3::player, 0, "SEAI: Normal squad fire restored. Sensor coordination is off until the mission is reloaded.");
   return true;
}

function SEAIEngage::linkWarning()
{
   if ($SEAIEngage::linkFault)
      return;
   $SEAIEngage::linkFault = true;
   SEAIEngageUI::setStatus("lost");
   SEAI::log("action=engagement_link_lost sequence=" @ $SEAIEngage::sequence);
   SEAIEngageUI::linkWarning($SEAIEngage::epoch);
}

function SEAIEngage::onOrder()
{
   if (!$SEAIEngage::active)
      return;
   if ($SEAIEngage::pending > 0)
      $SEAIEngage::sessionDecision = 2;
   SEAIEngageUI::close();
   $SEAIEngage::pending = 0;
   for (%s = 1; %s <= 3; %s++)
   {
      if (!SEAIEngage::managed(%s) || $SEAI::manualHold[%s])
      {
         SEAILane::cancel(%s, "manual_order", true);
         SEAIEngage::resetAssignment(%s);
         SEAIEngage::clearAllowed(%s);
         SEAIEngage::clearPosition(%s);
         $SEAIEngage::positionHolding[%s] = false;
         $SEAIEngage::assigned[%s] = 0;
         SEAISurvival::reset(%s);
      }
   }
   SEAIEngage::rebuildManaged();
}

function SEAIEngage::attacked(%victim, %attacker)
{
   if (!$SEAI::active || !SEAIHA3::validContext() || %attacker <= 0)
      return;
   %own = (%victim == $SEAIHA3::player);
   for (%s = 1; %s <= 3; %s++)
      if (SEAIWorld::valid(%s) && %victim == $SEAI::id[%s])
         %own = true;
   if (%own)
   {
      $SEAIEngage::lastIncoming = $SEAI::clock;
      $SEAIEngage::attackedTick[$SEAIEngage::epoch @ ":" @ %attacker] = $SEAI::clock + 1;
   }
}

function SEAIEngage::beginMailboxFrame(%generation, %cleanup, %sequence, %echoTick, %challenge, %request)
{
   // A recycled pathname is never an identity. Reject delayed/replayed contents
   // before any contact, health or capacitor observations can be accepted.
   $SEAIEngage::frame = 0;
   if (%request <= 0 || %request != $SEAIEngage::consumedRequest)
   {
      $SEAIEngage::frameReject = "request";
      return false;
   }
   return SEAIEngage::beginFrame(%generation, %cleanup, %sequence, %echoTick, %challenge);
}

function SEAIEngage::beginFrame(%generation, %cleanup, %sequence, %echoTick, %challenge)
{
   $SEAIEngage::frame = 0;
   $SEAIEngage::attemptSequence = %sequence;
   $SEAIEngage::attemptEcho = %echoTick;
   $SEAIEngage::frameReject = "none";
   if (!$SEAI::active || $SEAIEngage::disabled || !SEAIHA3::validContext() || $SEAIConfig::Mode != "enhanced")
      $SEAIEngage::frameReject = "context";
   else if (%generation != $SEAI::generation || %cleanup != $SEAIHA3::cleanupGroup)
      $SEAIEngage::frameReject = "generation";
   else if (%challenge != $SEAIEngage::challenge)
      $SEAIEngage::frameReject = "challenge";
   else if (%sequence <= $SEAIEngage::sequence)
      $SEAIEngage::frameReject = "sequence";
   else if (%echoTick > $SEAI::clock || $SEAI::clock - %echoTick > 2)
      $SEAIEngage::frameReject = "age";
   if ($SEAIEngage::frameReject != "none")
      return false;
   $SEAIEngage::sequence = %sequence;
   $SEAIEngage::frame = %sequence;
   $SEAIEngage::count = 0;
   $SEAIEngage::earlyCount = 0;
   $SEAIEngage::observedCount = 0;
   $SEAIEngage::combatObserved = false;
   $SEAIEngage::received = 0;
   $SEAIEngage::objectRejected = 0;
   $SEAIEngage::targetRejected = 0;
   $SEAIEngage::waiting = 0;
   return true;
}

function SEAIEngage::contact(%sequence, %id, %identity, %target, %x, %y, %z, %vx, %vy, %vz)
{
   if (%sequence != $SEAIEngage::frame || %sequence <= 0)
      return;
   $SEAIEngage::received++;
   if ($SEAIEngage::observedCount >= 64 || %id <= 0 || %identity <= 0 ||
       !isObject(%id) || SEAIHA3::isDead(%id))
   {
      $SEAIEngage::objectRejected++;
      return;
   }
   $SEAIEngage::observedDirection[$SEAIEngage::observedCount] = SEAIEngage::direction(%x, %y);
   $SEAIEngage::observedId[$SEAIEngage::observedCount] = %id;
   $SEAIEngage::observedCount++;
   // A target can switch between squad members during the mailbox delay.
   // Validate its current victim rather than rejecting that harmless switch.
   %target = getTargetId(%id);
   %own = (%target == $SEAIHA3::player);
   for (%s = 1; %s <= 3; %s++)
      if (SEAIWorld::valid(%s) && %target == $SEAI::id[%s])
         %own = true;
   %key = $SEAIEngage::epoch @ ":" @ %identity;
   %approaching = false;
   if (!%own && %target <= 0)
      %approaching = SEAIEngage::earlyContact(%id, %identity, %x, %y, %z, %vx, %vy, %vz);
   // Explicit Yes means engage now. It covers the named contacts and fresh,
   // steadily approaching reinforcements in this encounter, not every radar
   // dot. Keep authorization bound to native identity and the current battle.
   if ($SEAIEngage::sessionDecision == 1 && %approaching)
      $SEAIEngage::authorizedBattle[%key] = $SEAIEngage::battle;
   %authorized = ($SEAIEngage::sessionDecision == 1 &&
      $SEAIEngage::authorizedBattle[%key] == $SEAIEngage::battle);
   if (!%own && !%authorized)
   {
      $SEAIEngage::targetRejected++;
      return;
   }
   $SEAIEngage::combatObserved = true;
   %reference = %target;
   if (!%own) %reference = $SEAIHA3::player;
   %dx = getPosition(%reference, x) - %x;
   %dy = getPosition(%reference, y) - %y;
   %dz = getPosition(%reference, z) - %z;
   %distance = sqrt(%dx * %dx + %dy * %dy + %dz * %dz);
   if (%distance < 1)
      return;
   %approach = (%vx * %dx + %vy * %dy + %vz * %dz) / %distance;
   %key = $SEAIEngage::epoch @ ":" @ %identity;
   // Legacy console variables start empty. Do not assume empty equals zero.
   if (!$SEAIEngage::known[%key] || $SEAIEngage::decisionBattle[%key] != $SEAIEngage::battle)
   {
      $SEAIEngage::known[%key] = true;
      $SEAIEngage::decisionBattle[%key] = $SEAIEngage::battle;
      $SEAIEngage::decision[%key] = 0;
      $SEAIEngage::defense[%key] = false;
      $SEAIEngage::qualified[%key] = false;
      $SEAIEngage::since[%key] = $SEAI::clock;
   }
   if ($SEAIEngage::seen[%key] < $SEAI::clock - 2 || $SEAIEngage::target[%key] != %target)
   {
      $SEAIEngage::since[%key] = $SEAI::clock;
      $SEAIEngage::qualified[%key] = false;
   }
   $SEAIEngage::target[%key] = %target;
   $SEAIEngage::seen[%key] = $SEAI::clock;
   // An actual attack callback permits defense against this detected hostile
   // only. It never approves other contacts or changes the player's decision.
   %attackTick = $SEAIEngage::attackedTick[$SEAIEngage::epoch @ ":" @ %id];
   %recentAttack = (%attackTick > 0 && $SEAI::clock + 1 - %attackTick <= 6);
   if (%recentAttack && !$SEAIEngage::defense[%key])
   {
      $SEAIEngage::defense[%key] = true;
      $SEAIEngage::defending = true;
      SEAI::log("action=engagement_self_defense target=" @ %id @ " battle=" @ $SEAIEngage::battle);
   }
   // Player-authorized contacts need not acquire or shoot us first. Unapproved
   // contacts retain the normal targeting/aggression and self-defense checks.
   if (%authorized || $SEAIEngage::decision[%key] == 1 || $SEAIEngage::defense[%key])
      $SEAIEngage::qualified[%key] = true;
   if (!$SEAIEngage::qualified[%key])
   {
      if (!%recentAttack && %approach < 2)
      {
         $SEAIEngage::waiting++;
         $SEAIEngage::since[%key] = $SEAI::clock;
         return;
      }
      if (!%recentAttack && $SEAI::clock - $SEAIEngage::since[%key] < 2)
      {
         $SEAIEngage::waiting++;
         return;
      }
      $SEAIEngage::qualified[%key] = true;
   }
   // First-contact permission covers subsequent qualified threats this battle.
   // Apply it only after new contacts pass the normal aggression checks.
   if ($SEAIEngage::sessionDecision > 0)
      $SEAIEngage::decision[%key] = $SEAIEngage::sessionDecision;
   %i = $SEAIEngage::count;
   $SEAIEngage::ids[%i] = %id;
   $SEAIEngage::keys[%i] = %key;
   if (%approach < 0) %approach = 0;
   $SEAIEngage::urgency[%i] = (%approach + 1) / %distance;
   $SEAIEngage::direction[%i] = SEAIEngage::direction(%x, %y);
   $SEAIEngage::count++;
}

function SEAIEngage::earlyContact(%id, %identity, %x, %y, %z, %vx, %vy, %vz)
{
   %key = $SEAIEngage::epoch @ ":" @ $SEAIEngage::battle @ ":" @ %identity;
   %anchor = $SEAIHA3::player;
   %distance = 100000000;
   for (%s = 0; %s <= 3; %s++)
   {
      %mate = $SEAIHA3::player;
      if (%s > 0) %mate = $SEAI::id[%s];
      %valid = isObject(%mate);
      if (%s > 0) %valid = SEAIWorld::valid(%s);
      if (%valid)
      {
         %dx = getPosition(%mate, x) - %x;
         %dy = getPosition(%mate, y) - %y;
         %dz = getPosition(%mate, z) - %z;
         %d = sqrt(%dx * %dx + %dy * %dy + %dz * %dz);
         if (%d < %distance)
         {
            %anchor = %mate;
            %distance = %d;
            %dot = %vx * %dx + %vy * %dy + %vz * %dz;
         }
      }
   }
   %speed = sqrt(%vx * %vx + %vy * %vy + %vz * %vz);
   // Enemy's OWN velocity must be directed substantially toward the squad.
   // Driving toward a stationary enemy or a sideways patrol cannot qualify.
   if (%distance < 1 || %distance > 10000000 || %dot / %distance < 5 ||
       %dot / %distance < %speed * 0.5)
   {
      $SEAIEngage::earlyKnown[%key] = false;
      return;
   }
   if (!$SEAIEngage::earlyKnown[%key] || $SEAI::clock - $SEAIEngage::earlySeen[%key] > 2 ||
       $SEAIEngage::earlyAnchor[%key] != %anchor)
   {
      $SEAIEngage::earlyKnown[%key] = true;
      $SEAIEngage::earlySince[%key] = $SEAI::clock;
      $SEAIEngage::earlyDistance[%key] = %distance;
      $SEAIEngage::earlyAnchor[%key] = %anchor;
   }
   $SEAIEngage::earlySeen[%key] = $SEAI::clock;
   if ($SEAI::clock - $SEAIEngage::earlySince[%key] < 3 ||
       $SEAIEngage::earlyDistance[%key] - %distance < 5)
      return;
   %i = $SEAIEngage::earlyCount;
   $SEAIEngage::earlyIds[%i] = %id;
   $SEAIEngage::earlyKeys[%i] = $SEAIEngage::epoch @ ":" @ %identity;
   $SEAIEngage::earlyDirection[%i] = SEAIEngage::direction(%x, %y);
   $SEAIEngage::earlyCount++;
   return true;
}

function SEAIEngage::endFrame(%sequence)
{
   if (%sequence <= 0 || %sequence != $SEAIEngage::frame)
      return;
   $SEAIEngage::frame = 0;
   $SEAIEngage::lastFrame = $SEAI::clock;
   if ($SEAIEngage::linkFault)
   {
      $SEAIEngage::linkFault = false;
      SEAIEngageUI::clearLinkWarning();
      SEAIEngageUI::setStatus("active");
      SEAI::log("action=engagement_link_restored sequence=" @ %sequence);
      say($SEAIHA3::player, 0, "SEAI: Sensor link restored. Engagement permission requests are available again.");
   }
   if (!$SEAIEngage::active)
   {
      if (!SEAIEngage::rebuildManaged())
         return;
      $SEAIEngage::active = true;
      SEAIEngageUI::setStatus("active");
      SEAI::log("action=engagement_connected");
      say($SEAIHA3::player, 0, "SEAI sensor link active. Permission is required to initiate combat; confirmed attackers may be engaged in self-defense. Direct squad orders take priority.");
   }
}

function SEAIEngage::direction(%x, %y)
{
   // Map convention: +Y up/north, +X right/east. Verify against mission map.
   %dx = %x - getPosition($SEAIHA3::player, x);
   %dy = %y - getPosition($SEAIHA3::player, y);
   %ax = %dx;
   %ay = %dy;
   if (%ax < 0) %ax = -%ax;
   if (%ay < 0) %ay = -%ay;
   if (%ax < 1 && %ay < 1)
      return "unknown";
   if (%ax < %ay * 0.414214)
   {
      if (%dy >= 0) return "N";
      return "S";
   }
   if (%ay < %ax * 0.414214)
   {
      if (%dx >= 0) return "E";
      return "W";
   }
   if (%dy >= 0)
   {
      if (%dx >= 0) return "NE";
      return "NW";
   }
   if (%dx >= 0) return "SE";
   return "SW";
}

function SEAIEngage::answer(%token, %yes)
{
   if (!$SEAIEngage::active || %token <= 0 || %token != $SEAIEngage::pending ||
       $SEAI::clock - $SEAIEngage::lastFrame > 2)
      return;
   $SEAIEngage::sessionDecision = 2;
   if (%yes) $SEAIEngage::sessionDecision = 1;
   // Record the requested native identities. The next fresh sensor frame
   // admits them to normal target selection, movement and weapon safety.
   for (%i = 0; %i < $SEAIEngage::pendingCount; %i++)
   {
      %key = $SEAIEngage::pendingKeys[%i];
      $SEAIEngage::decision[%key] = 2;
      if (%yes && isObject($SEAIEngage::pendingIds[%i]) && !SEAIHA3::isDead($SEAIEngage::pendingIds[%i]))
      {
         $SEAIEngage::decision[%key] = 1;
         $SEAIEngage::authorizedBattle[%key] = $SEAIEngage::battle;
      }
   }
   $SEAIEngage::pending = 0;
   SEAI::log("action=engagement_answer token=" @ %token @ " yes=" @ %yes @ " scope=battle battle=" @ $SEAIEngage::battle);
}

function SEAIEngage::updateBattle()
{
   if (($SEAIEngage::sessionDecision == 0 && !$SEAIEngage::defending) || $SEAIEngage::pending > 0)
      return;
   // Missing data is not peace. Require continuously fresh accepted frames,
   // no hostile currently targeting the squad, and no recent incoming attack.
   if ($SEAIEngage::lastFrame != $SEAI::clock || $SEAIEngage::combatObserved || $SEAIEngage::earlyCount > 0)
   {
      $SEAIEngage::quietSince = -1;
      return;
   }
   if ($SEAIEngage::quietSince < 0)
      $SEAIEngage::quietSince = $SEAI::clock;
   if ($SEAIEngage::lastIncoming > $SEAIEngage::quietSince)
      $SEAIEngage::quietSince = $SEAIEngage::lastIncoming;
   if ($SEAI::clock - $SEAIEngage::quietSince < $SEAIEngage::quietSeconds)
      return;
   $SEAIEngage::battle++;
   $SEAIEngage::sessionDecision = 0;
   $SEAIEngage::defending = false;
   $SEAIEngage::quietSince = -1;
   $SEAIEngage::priority = 0;
   $SEAIEngage::priorityKey = "";
   $SEAIEngage::prioritySeen = -100;
   SEAI::log("action=engagement_battle_ended next_battle=" @ $SEAIEngage::battle);
   say($SEAIHA3::player, 0, "SEAI: Combat has been quiet for 20 seconds. The next confirmed contact will request engagement permission.");
}

function SEAIEngage::canShoot(%s, %id)
{
   return SEAIEngage::managed(%s) && !$SEAI::manualHold[%s] &&
      !$SEAI::safetyHold[%s] && SEAI::withinLoadout(%s, getDistance($SEAI::id[%s], %id)) &&
      !SEAIWorld::blocked(%s, %id, false);
}

function SEAIEngage::canEngage(%s)
{
   return SEAIEngage::managed(%s) && !$SEAI::manualHold[%s];
}

// A fitted-loadout preference, not a claim that ammunition or LOS is available.
// The lower median prevents one long-range launcher from stranding the rest
// of a mixed loadout outside its useful range. Unknown loadouts keep stock AI.
function SEAIEngage::positionBand(%s)
{
   $SEAIEngage::stopRange[%s] = 0;
   $SEAIEngage::resumeRange[%s] = 0;
   if (!SEAIEngage::canEngage(%s)) return false;
   %count = getWeaponCount($SEAI::id[%s]);
   if (%count <= 0 || %count > 12) return false;
   for (%i = 0; %i < %count; %i++)
   {
      %weapon = getWeaponId($SEAI::id[%s], %i);
      %range = $SEAIRange::maximum[%weapon];
      if (%range <= 0 || %range > 5000) return false;
      %ranges[%i] = %range;
   }
   // Count values on either side instead of relying on unavailable sort APIs.
   %selected = 0;
   for (%i = 0; %i < %count; %i++)
   {
      %below = 0;
      %atOrBelow = 0;
      for (%j = 0; %j < %count; %j++)
      {
         if (%ranges[%j] < %ranges[%i]) %below++;
         if (%ranges[%j] <= %ranges[%i]) %atOrBelow++;
      }
      if (%below < %count * 0.5 && %atOrBelow >= %count * 0.5)
         %selected = %ranges[%i];
   }
   if (%selected <= 0) return false;
   $SEAIEngage::stopRange[%s] = %selected * 0.6;
   $SEAIEngage::resumeRange[%s] = %selected * 0.75;
   return true;
}

function SEAIEngage::position(%s, %target)
{
   SEAIEngage::clearPosition(%s);
   %holding = false;
   %distance = 0;
   if (%target > 0 && SEAIEngage::canEngage(%s))
   {
      if ($SEAIEngage::positionTarget[%s] != %target || $SEAI::clock >= $SEAIEngage::positionRefresh[%s])
      {
         SEAIEngage::positionBand(%s);
         $SEAIEngage::positionRefresh[%s] = $SEAI::clock + 5;
      }
      %distance = getDistance($SEAI::id[%s], %target);
      %limit = $SEAIEngage::stopRange[%s];
      if ($SEAIEngage::positionHolding[%s] && $SEAIEngage::positionTarget[%s] == %target)
         %limit = $SEAIEngage::resumeRange[%s];
      // Only advertise an already approved firing opportunity. The native
      // adapter must separately validate actual target LOS before stopping.
      if (%limit > 0 && %distance <= %limit && SEAIEngage::canShoot(%s, %target) &&
          $SEAIEngage::allowed[%s] > 0 && getTargetId($SEAI::id[%s]) == %target)
      {
         %set = SEAIEngage::newSet("SEAIPositionHold" @ %s);
         $SEAIEngage::positionSet[%s] = %set;
         if (%set > 0)
         {
            addToSet(%set, %target);
            %holding = true;
         }
      }
   }
   if (%holding != $SEAIEngage::positionHolding[%s] ||
       (%holding && %target != $SEAIEngage::positionTarget[%s]))
      SEAI::log("action=position_request slot=" @ %s @ " target=" @ %target @
         " hold=" @ %holding @ " distance=" @ %distance @
         " stop_range=" @ $SEAIEngage::stopRange[%s] @ " resume_range=" @ $SEAIEngage::resumeRange[%s]);
   $SEAIEngage::positionHolding[%s] = %holding;
   $SEAIEngage::positionTarget[%s] = %target;
}

function SEAIEngage::slotDiagnostic(%s, %target)
{
   %reason = "no_fresh_approved_target";
   if (!SEAIEngage::managed(%s)) %reason = "manual_command_or_unavailable";
   else if ($SEAI::manualHold[%s]) %reason = "manual_hold";
   else if (%target > 0)
   {
      %reason = "permitted";
      if ($SEAI::safetyHold[%s]) %reason = "friendly_fire_hold";
      else if (!SEAI::withinLoadout(%s, getDistance($SEAI::id[%s], %target))) %reason = "outside_weapon_range";
      else if (SEAIWorld::blocked(%s, %target, false)) %reason = "blocked_fire_lane";
   }
   if (%reason != $SEAIEngage::lastReason[%s] || %target != $SEAIEngage::lastReasonTarget[%s] ||
       $SEAI::clock >= $SEAIEngage::nextSlotLog[%s])
   {
      $SEAIEngage::lastReason[%s] = %reason;
      $SEAIEngage::lastReasonTarget[%s] = %target;
      $SEAIEngage::nextSlotLog[%s] = $SEAI::clock + 10;
      SEAI::log("action=engagement_slot slot=" @ %s @ " target=" @ %target @ " reason=" @ %reason);
   }
}

function SEAIEngage::tick()
{
   if ($SEAIEngage::disabled)
      return;
   $SEAISensorMailbox::request++;
   $SEAISensorMailbox::slot++;
   if ($SEAISensorMailbox::slot > 32)
      $SEAISensorMailbox::slot = 1;
   SEAI::log("action=engagement_ping controller=" @ $SEAI::generation @
      " cleanup=" @ $SEAIHA3::cleanupGroup @ " tick=" @ $SEAI::clock @
      " epoch=" @ $SEAIEngage::epoch @ " request=" @ $SEAISensorMailbox::request @ " slot=" @ $SEAISensorMailbox::slot @
      " challenge=" @ $SEAIEngage::challenge);
   // Consume each request once, rotating 32 preindexed, fixed-size resources.
   // No global resource purge or search-path rebuild is needed.
   $SEAIEngage::attemptSequence = 0;
   $SEAIEngage::attemptEcho = 0;
   $SEAIEngage::frameReject = "not_executed";
   $SEAIEngage::consumedRequest = $SEAIEngage::previousRequest;
   if ($SEAIEngage::previousRequest > 0 && $SEAIEngage::previousSlot > 0 && $SEAIEngage::previousSlot <= 32)
      exec(SEAIEngage::mailbox($SEAIEngage::previousSlot));
   $SEAIEngage::previousRequest = $SEAISensorMailbox::request;
   $SEAIEngage::previousSlot = $SEAISensorMailbox::slot;
   if ($SEAI::clock >= $SEAIEngage::nextDiagnostic)
   {
      $SEAIEngage::nextDiagnostic = $SEAI::clock + 10;
      SEAI::log("action=engagement_state active=" @ $SEAIEngage::active @
         " sequence=" @ $SEAIEngage::sequence @ " age=" @ ($SEAI::clock - $SEAIEngage::lastFrame) @
         " attempted=" @ $SEAIEngage::attemptSequence @ " echo=" @ $SEAIEngage::attemptEcho @
         " consumed=" @ $SEAIEngage::consumedRequest @
         " rejection=" @ $SEAIEngage::frameReject @
         " received=" @ $SEAIEngage::received @ " qualified=" @ $SEAIEngage::count @
         " observed=" @ $SEAIEngage::observedCount @
         " approaching=" @ $SEAIEngage::earlyCount @
         " object_rejected=" @ $SEAIEngage::objectRejected @ " target_rejected=" @ $SEAIEngage::targetRejected @
         " waiting=" @ $SEAIEngage::waiting @ " pending=" @ $SEAIEngage::pending);
   }
   if (!$SEAIEngage::active)
      return;
   if ($SEAI::clock - $SEAIEngage::lastFrame > 2)
   {
      $SEAIEngage::challenger = "";
      $SEAIEngage::quietSince = -1;
      if ($SEAIEngage::pending > 0)
         $SEAIEngage::sessionDecision = 2;
      SEAIEngageUI::close();
      $SEAIEngage::pending = 0;
      for (%s = 1; %s <= 3; %s++)
      {
         SEAILane::cancel(%s, "sensor_stale", true);
         SEAIEngage::resetAssignment(%s);
         SEAIEngage::clearAllowed(%s);
         SEAIEngage::clearPosition(%s);
         $SEAIEngage::positionHolding[%s] = false;
         if (SEAIEngage::managed(%s) && ($SEAIEngage::assigned[%s] > 0 ||
             ($SEAISurvival::protecting[%s] && $SEAISurvival::movement[%s] == "formation")))
         {
            order($SEAI::id[%s], Clear, True);
            order($SEAI::id[%s], HoldPosition, True);
            $SEAIEngage::assigned[%s] = 0;
            if ($SEAISurvival::protecting[%s])
            {
               $SEAISurvival::movement[%s] = "hold";
               $SEAISurvival::nextMove[%s] = $SEAI::clock + 5;
            }
         }
      }
      SEAIEngage::linkWarning();
      return;
   }
   SEAIEngage::updateBattle();
   // Choose a stable approved target independently of whether a shot is safe
   // right now. Fire-lane/range holds must not prevent an approach order.
   %best = -1;
   %score = -1;
   %bestUrgency = -1;
   %current = -1;
   %unknown = -1;
   for (%i = 0; %i < $SEAIEngage::count; %i++)
   {
      %key = $SEAIEngage::keys[%i];
      if ($SEAIEngage::sessionDecision > 0)
         $SEAIEngage::decision[%key] = $SEAIEngage::sessionDecision;
      // Actual incoming fire authorizes immediate defense, but must not erase
      // the first-contact permission question for this battle.
      if (!$SEAIEngage::decision[%key] && %unknown < 0)
         %unknown = %i;
      %reachable = false;
      for (%s = 1; %s <= 3; %s++)
         if (SEAIEngage::canEngage(%s))
            %reachable = true;
      if (($SEAIEngage::decision[%key] == 1 || $SEAIEngage::defense[%key]) && %reachable &&
          $SEAIEngage::ids[%i] == $SEAIEngage::priority && %key == $SEAIEngage::priorityKey)
         %current = %i;
      if (($SEAIEngage::decision[%key] == 1 || $SEAIEngage::defense[%key]) && %reachable)
      {
         %threat = SEAIThreat::score($SEAIEngage::ids[%i], %key);
         $SEAIEngage::threat[%i] = %threat;
         if (%threat > %score || (%threat == %score && $SEAIEngage::urgency[%i] > %bestUrgency))
         {
            %best = %i;
            %score = %threat;
            %bestUrgency = $SEAIEngage::urgency[%i];
         }
      }
   }
   // Start with the strongest permitted contact. Keep focused fire unless a
   // >=50% stronger challenger persists for two seconds, after five seconds
   // on the current target. Minor rating/range changes cannot churn targets.
   if (%current >= 0)
   {
      if (%best != %current && %score >= $SEAIEngage::threat[%current] * 1.5 &&
          %score > $SEAIEngage::threat[%current])
      {
         if ($SEAIEngage::challenger != $SEAIEngage::keys[%best] ||
             $SEAI::clock - $SEAIEngage::challengerSeen > 1)
         {
            $SEAIEngage::challenger = $SEAIEngage::keys[%best];
            $SEAIEngage::challengerSince = $SEAI::clock;
         }
         $SEAIEngage::challengerSeen = $SEAI::clock;
         if ($SEAI::clock - $SEAIEngage::challengerSince < 2 ||
             $SEAI::clock - $SEAIEngage::prioritySince < 5)
            %best = %current;
      }
      else
      {
         $SEAIEngage::challenger = "";
         %best = %current;
      }
   }
   else
   {
      $SEAIEngage::challenger = "";
      if ($SEAIEngage::priority > 0 && isObject($SEAIEngage::priority) &&
          !SEAIHA3::isDead($SEAIEngage::priority) && $SEAI::clock - $SEAIEngage::prioritySeen <= 3)
         %best = -1;
   }
   if (%best >= 0)
   {
      if ($SEAIEngage::priorityKey != $SEAIEngage::keys[%best])
      {
         $SEAIEngage::prioritySince = $SEAI::clock;
         $SEAIEngage::challenger = "";
         SEAI::log("action=engagement_priority target=" @ $SEAIEngage::ids[%best] @
            " estimated_cv=" @ $SEAIEngage::threat[%best] @ " previous=" @ $SEAIEngage::priority);
      }
      $SEAIEngage::priority = $SEAIEngage::ids[%best];
      $SEAIEngage::priorityKey = $SEAIEngage::keys[%best];
      $SEAIEngage::prioritySeen = $SEAI::clock;
   }
   if ($SEAIEngage::sessionDecision == 0 && $SEAIEngage::pending == 0 &&
       (%unknown >= 0 || $SEAIEngage::earlyCount > 0))
   {
      $SEAIEngage::pendingEarly = (%unknown < 0);
      %direction = $SEAIEngage::direction[%unknown];
      if ($SEAIEngage::pendingEarly) %direction = $SEAIEngage::earlyDirection[0];
      $SEAIEngage::pendingCount = 0;
      %limit = $SEAIEngage::count;
      if ($SEAIEngage::pendingEarly) %limit = $SEAIEngage::earlyCount;
      for (%i = 0; %i < %limit; %i++)
      {
         %key = $SEAIEngage::keys[%i];
         %id = $SEAIEngage::ids[%i];
         %bearing = $SEAIEngage::direction[%i];
         if ($SEAIEngage::pendingEarly)
         {
            %key = $SEAIEngage::earlyKeys[%i];
            %id = $SEAIEngage::earlyIds[%i];
            %bearing = $SEAIEngage::earlyDirection[%i];
         }
         if (($SEAIEngage::pendingEarly || !$SEAIEngage::decision[%key]) && %bearing == %direction)
         {
            $SEAIEngage::pendingKeys[$SEAIEngage::pendingCount] = %key;
            $SEAIEngage::pendingIds[$SEAIEngage::pendingCount] = %id;
            $SEAIEngage::pendingCount++;
         }
      }
      $SEAIEngage::token++;
      $SEAIEngage::pending = $SEAIEngage::token;
      %observed = 0;
      for (%i = 0; %i < $SEAIEngage::observedCount; %i++)
         if ($SEAIEngage::observedDirection[%i] == %direction)
            %observed++;
      %shown = false;
      if ($SEAIEngage::pendingEarly)
         %shown = SEAIEngageUI::showEarly($SEAIEngage::pending, $SEAIEngage::pendingCount, %observed, %direction);
      else
         %shown = SEAIEngageUI::showCounts($SEAIEngage::pending, $SEAIEngage::pendingCount, %observed, %direction);
      if (!%shown)
      {
         SEAI::log("action=engagement_prompt_rejected token=" @ $SEAIEngage::pending @
            " count=" @ $SEAIEngage::pendingCount @ " direction=" @ %direction);
         $SEAIEngage::pending = 0;
      }
      else
         SEAI::log("action=engagement_prompt token=" @ $SEAIEngage::token @
            " count=" @ $SEAIEngage::pendingCount @ " observed=" @ %observed @ " direction=" @ %direction @
            " early=" @ $SEAIEngage::pendingEarly @ " yes_policy=engage_now");
   }
   for (%s = 1; %s <= 3; %s++)
   {
      SEAIEngage::clearAllowed(%s);
      SEAIEngage::clearPosition(%s);
      %target = 0;
      %protect = SEAISurvival::tick(%s);
      %selected = SEAIEngage::selectForSlot(%s, %best, %protect);
      %selectedKey = "";
      if (%selected >= 0)
      {
         %target = $SEAIEngage::ids[%selected];
         %selectedKey = $SEAIEngage::keys[%selected];
      }
      if ($SEAIEngage::selectedKey[%s] != %selectedKey)
      {
         $SEAIEngage::selectedKey[%s] = %selectedKey;
         $SEAIEngage::selectionSince[%s] = $SEAI::clock;
         if (%target > 0 && SEAIEngage::canEngage(%s) && !%protect)
            SEAI::log("action=engagement_weapon_assignment slot=" @ %s @ " target=" @ %target @
               " primary=" @ $SEAIEngage::priority @ " secondary=" @ (%selected != %best) @
               " fitted_in_band=" @ SEAIEngage::weaponFit(%s, %target));
      }
      SEAIEngage::slotDiagnostic(%s, %target);
      %recover = SEAILane::tick(%s, %target, %protect);
      if (!%recover && %target > 0 && SEAIEngage::canEngage(%s))
      {
         $SEAIEngage::lastEligible[%s] = $SEAI::clock;
         if (SEAIEngage::canShoot(%s, %target))
         {
            %set = SEAIEngage::newSet("SEAIEngageAllowed" @ %s);
            $SEAIEngage::allowed[%s] = %set;
            if (%set > 0) addToSet(%set, %target);
         }
         if (!%protect && $SEAIEngage::assigned[%s] != %target)
         {
            order($SEAI::id[%s], Attack, %target);
            // Stock squad Attack uses this flag to restrain opportunistic
            // pursuit; it does not cancel the explicit attack task's movement.
            order($SEAI::id[%s], HoldPosition, True);
            if ($SEAI::safetyHold[%s]) order($SEAI::id[%s], HoldFire, True);
            $SEAIEngage::assigned[%s] = %target;
            SEAI::log("action=engagement_assign slot=" @ %s @ " target=" @ %target);
         }
      }
      else if (!%recover && !%protect && $SEAIEngage::assigned[%s] > 0 && SEAIEngage::managed(%s))
      {
         // A brief missing observation removes firing permission immediately,
         // but does not erase and rebuild the same native attack every second.
         if ($SEAI::manualHold[%s] || SEAIHA3::isDead($SEAIEngage::assigned[%s]) ||
             !isObject($SEAIEngage::assigned[%s]) || $SEAI::clock - $SEAIEngage::lastEligible[%s] > 3)
         {
            order($SEAI::id[%s], Clear, True);
            // Clearing an attack alone leaves stock fallback following. Restore
            // the actual formation task, using the stock Join On Me sequence.
            // Keep manual Hold Fire stationary and never replace manual orders.
            if (!$SEAI::manualHold[%s])
               order($SEAI::id[%s], Formation);
            order($SEAI::id[%s], HoldPosition, True);
            $SEAIEngage::assigned[%s] = 0;
            if (!$SEAI::manualHold[%s])
               SEAI::log("action=engagement_regroup slot=" @ %s @ " spacing=stock");
            SEAI::log("action=engagement_pause slot=" @ %s @ " reason=contact_lost_or_hold");
         }
      }
      // A missing contact revokes the stop request immediately, even during
      // the existing brief grace period for keeping the native attack task.
      if (%recover)
         $SEAIEngage::positionHolding[%s] = false;
      else if (%protect)
      {
         $SEAIEngage::positionHolding[%s] = false;
         SEAISurvival::move(%s);
      }
      else
         SEAIEngage::position(%s, %target);
   }
}

// Assignment uses fitted weapon bands, not live ammunition, damage or LOS.
// Unknown loadouts keep shared focus; the native gates still decide each shot.
function SEAIEngage::missileAssignmentFloor(%weapon)
{
   // Same distance floor as missile_policy.h / missile_launch_policy.py.
   // Actor-center distance is only an assignment estimate; the native check
   // still uses the actual muzzle and predicted target for launch permission.
   if (%weapon == 124 || %weapon == 125) return 100;
   if (%weapon == 126 || %weapon == 127) return 93.75;
   if (%weapon == 128 || %weapon == 129) return 131.25;
   if (%weapon == 130) return 80;
   if (%weapon == 147) return 60;
   return -1;
}

function SEAIEngage::weaponFit(%s, %target)
{
   %count = getWeaponCount($SEAI::id[%s]);
   if (%count <= 0 || %count > 12) return -1;
   %distance = getDistance($SEAI::id[%s], %target);
   %fit = 0;
   for (%w = 0; %w < %count; %w++)
   {
      %weapon = getWeaponId($SEAI::id[%s], %w);
      %maximum = $SEAIRange::maximum[%weapon];
      %minimum = $SEAIRange::minimum[%weapon];
      if (%maximum <= 0 || %maximum > 5000 || %minimum < 0 || %minimum >= %maximum * 0.8)
         return -1;
      if (%distance >= %minimum && %distance <= %maximum * 0.8 &&
          %distance > SEAIEngage::missileAssignmentFloor(%weapon)) %fit++;
   }
   return %fit;
}

function SEAIEngage::resetAssignment(%s)
{
   $SEAIEngage::assignmentPrimary[%s] = "";
   $SEAIEngage::selectedKey[%s] = "";
   $SEAIEngage::selectionSince[%s] = -100;
   $SEAIEngage::selectionSeen[%s] = -100;
   $SEAIEngage::unsuitableSince[%s] = -1;
   $SEAIEngage::suitableSince[%s] = -1;
   $SEAIEngage::alternativeKey[%s] = "";
   $SEAIEngage::alternativeSince[%s] = -1;
}

function SEAIEngage::selectForSlot(%s, %primary, %protect)
{
   if (%primary < 0 || !SEAIEngage::canEngage(%s) || %protect)
   {
      SEAIEngage::resetAssignment(%s);
      return %primary;
   }
   %primaryKey = $SEAIEngage::keys[%primary];
   if ($SEAIEngage::assignmentPrimary[%s] != %primaryKey ||
       $SEAI::clock - $SEAIEngage::selectionSeen[%s] > 2)
   {
      SEAIEngage::resetAssignment(%s);
      $SEAIEngage::assignmentPrimary[%s] = %primaryKey;
   }
   $SEAIEngage::selectionSeen[%s] = $SEAI::clock;
   %fit = SEAIEngage::weaponFit(%s, $SEAIEngage::ids[%primary]);
   if (%fit < 0)
   {
      $SEAIEngage::unsuitableSince[%s] = -1;
      $SEAIEngage::suitableSince[%s] = -1;
      $SEAIEngage::alternativeKey[%s] = "";
      return %primary;
   }
   %blocked = SEAIWorld::blocked(%s, $SEAIEngage::ids[%primary], false);
   %poor = (%fit == 0 || %blocked);
   if (%poor)
   {
      $SEAIEngage::suitableSince[%s] = -1;
      if ($SEAIEngage::unsuitableSince[%s] < 0) $SEAIEngage::unsuitableSince[%s] = $SEAI::clock;
   }
   else
   {
      $SEAIEngage::unsuitableSince[%s] = -1;
      if ($SEAIEngage::suitableSince[%s] < 0) $SEAIEngage::suitableSince[%s] = $SEAI::clock;
   }
   %current = -1;
   %alternative = -1;
   %score = -1;
   for (%i = 0; %i < $SEAIEngage::count; %i++)
   {
      %key = $SEAIEngage::keys[%i];
      %id = $SEAIEngage::ids[%i];
      // Only the fresh, identity-qualified contact list can supply targets.
      if (($SEAIEngage::decision[%key] == 1 || $SEAIEngage::defense[%key]) &&
          isObject(%id) && !SEAIHA3::isDead(%id))
      {
         if (%key == $SEAIEngage::selectedKey[%s]) %current = %i;
         if (%i != %primary && SEAIEngage::weaponFit(%s, %id) > 0 &&
             !SEAIWorld::blocked(%s, %id, false) && $SEAIEngage::threat[%i] > %score)
         {
            %alternative = %i;
            %score = $SEAIEngage::threat[%i];
         }
      }
   }
   // Let a bounded lane maneuver finish if its exact target remains approved.
   if ($SEAILane::active[%s] && %current >= 0) return %current;
   if (%current >= 0 && %current != %primary &&
       SEAIEngage::weaponFit(%s, $SEAIEngage::ids[%current]) > 0 &&
       !SEAIWorld::blocked(%s, $SEAIEngage::ids[%current], false))
   {
      if (%poor || $SEAI::clock - $SEAIEngage::selectionSince[%s] < 5 ||
          $SEAI::clock - $SEAIEngage::suitableSince[%s] < 2)
         return %current;
   }
   if (!%poor || %alternative < 0)
   {
      $SEAIEngage::alternativeKey[%s] = "";
      return %primary;
   }
   %key = $SEAIEngage::keys[%alternative];
   if ($SEAIEngage::alternativeKey[%s] != %key)
   {
      $SEAIEngage::alternativeKey[%s] = %key;
      $SEAIEngage::alternativeSince[%s] = $SEAI::clock;
   }
   // Approach the main threat immediately. Divert only after sustained poor
   // fit and a stable, shootable alternative; never idle waiting for a vote.
   if ($SEAI::clock - $SEAIEngage::unsuitableSince[%s] < 3 ||
       $SEAI::clock - $SEAIEngage::alternativeSince[%s] < 2)
      return %primary;
   return %alternative;
}

function SEAIEngage::mailbox(%request)
{
   return "seai-engagement-ring-" @ %request @ ".cs";
}
