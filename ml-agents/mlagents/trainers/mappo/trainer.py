# # Unity ML-Agents Toolkit
# ## ML-Agent Learning (MAPPO)
#Multi-agent PPO with a centralized critic, see https://arxiv.org/abs/2103.01955

from typing import cast,Dict, Any, Type
import numpy as np

from mlagents_envs.base_env import BehaviorSpec
from mlagents_envs.logging_util import get_logger

from mlagents.trainers.buffer import BufferKey , RewardSignalUtil
from mlagents.trainers.trainer.on_policy_trainer import OnPolicyTrainer
from mlagents.trainers.policy.policy import Policy

from mlagents.trainers.trainer.trainer_utils import get_gae
from mlagents.trainers.policy.torch_policy import TorchPolicy

from mlagents.trainers.trajectory import Trajectory
from mlagents.trainers.behavior_id_utils import BehaviorIdentifiers
from mlagents.trainers.settings import TrainerSettings
from mlagents.trainers.torch_entities.networks import SimpleActor

from mlagents.trainers.mappo.optimizer_torch import TorchMAPPOOptimizer, MAPPOSettings


logger =get_logger(__name__)

TRAINER_NAME ="mappo"



class MAPPOTrainer (OnPolicyTrainer):
    #mostly mirrors PPOTrainer, but the critic gets the group obs too
    #so advantages/returns end up averaged accross teammates at the end

    def __init__(
        self,
        behavior_name:str,
        reward_buff_cap :int ,
        trainer_settings:TrainerSettings ,
        training: bool,
        load: bool,
        seed: int,
        artifact_path :str,
    ):
        super().__init__(
            behavior_name ,
            reward_buff_cap,
            trainer_settings ,
            training,
            load ,
            seed ,
            artifact_path,
        )
        self.hyperparameters:MAPPOSettings =cast (
            MAPPOSettings , self.trainer_settings.hyperparameters
        )
        self.seed = seed
        self.policy : TorchPolicy =None  # type: ignore
        self.optimizer :TorchMAPPOOptimizer=None  #type: ignore

    def _process_trajectory( self , trajectory:Trajectory)-> None:
        super ( )._process_trajectory ( trajectory)
        agent_id =trajectory.agent_id
        agent_buffer_trajectory= trajectory.to_agentbuffer( )

        if self.is_training:
            self.policy.actor.update_normalization( agent_buffer_trajectory )
            self.optimizer.critic.update_normalization(agent_buffer_trajectory)

        # group obs goes in here too, thats the whole point vs plain ppo.
        #only count it as a real terminal when the whole group is done as well
        (
            value_estimates,
            value_next ,
            value_memories ,
        ) = self.optimizer.get_group_trajectory_value_estimates (
            agent_buffer_trajectory ,
            trajectory.next_obs,
            trajectory.next_group_obs,
            trajectory.all_group_dones_reached
            and trajectory.done_reached
            and not trajectory.interrupted ,
            agent_id ,
        )

        if value_memories is not None:
            agent_buffer_trajectory[BufferKey.CRITIC_MEMORY].set( value_memories)

        for name , v in value_estimates.items() :
            agent_buffer_trajectory[RewardSignalUtil.value_estimates_key(name)].extend(
                v
            )
            self._stats_reporter.add_stat(
                f"Policy/{self.optimizer.reward_signals[name].name.capitalize()} Value Estimate",
                np.mean (v),
            )

        self.collected_rewards["environment"] [agent_id]+= np.sum(
            agent_buffer_trajectory [ BufferKey.ENVIRONMENT_REWARDS ]
        )
        for name ,reward_signal in self.optimizer.reward_signals.items( ) :
            evaluate_result=(
                reward_signal.evaluate( agent_buffer_trajectory)*reward_signal.strength
            )

            agent_buffer_trajectory[ RewardSignalUtil.rewards_key(name)].extend(
                evaluate_result
            )
            self.collected_rewards[ name][agent_id ] +=np.sum( evaluate_result)

        #gae per reward signal, then mean them down into one advantage/return
        tmp_advantages=[ ]
        tmp_returns=[ ]
        for name in self.optimizer.reward_signals :
            bootstrap_value=value_next[name ]
            local_rewards= agent_buffer_trajectory [
                RewardSignalUtil.rewards_key(name )
            ].get_batch ()


            local_value_estimates =agent_buffer_trajectory [
                RewardSignalUtil.value_estimates_key(name)
            ].get_batch ( )

            local_advantage =get_gae (
                rewards=local_rewards,
                value_estimates = local_value_estimates,
                value_next = bootstrap_value,
                gamma= self.optimizer.reward_signals [name].gamma,
                lambd=self.hyperparameters.lambd,
            )
            local_return = local_advantage+local_value_estimates
            agent_buffer_trajectory [RewardSignalUtil.returns_key( name)].set (local_return )
            agent_buffer_trajectory[RewardSignalUtil.advantage_key( name)].set (
                local_advantage
            )

            tmp_advantages.append(local_advantage)

            tmp_returns.append ( local_return)

        global_advantages= list (
            np.mean(np.array(tmp_advantages, dtype =np.float32) , axis =0)
        )
        global_returns=list ( np.mean ( np.array(tmp_returns,dtype=np.float32), axis= 0) )
        #print("adv", np.mean(global_advantages))  # kept this around while tuning
        agent_buffer_trajectory [BufferKey.ADVANTAGES ].set(global_advantages )

        agent_buffer_trajectory[BufferKey.DISCOUNTED_RETURNS].set( global_returns)

        self._append_to_update_buffer( agent_buffer_trajectory )

        if trajectory.done_reached:
            self._update_end_episode_stats(agent_id, self.optimizer)

    def create_optimizer ( self) ->TorchMAPPOOptimizer :
        return TorchMAPPOOptimizer(self.policy ,self.trainer_settings)

    def create_policy (
        self, parsed_behavior_id: BehaviorIdentifiers, behavior_spec: BehaviorSpec
    ) ->TorchPolicy :
        actor_cls: Type[SimpleActor] = SimpleActor
        actor_kwargs : Dict [ str, Any] = {
            "conditional_sigma" : False ,
            "tanh_squash" : False ,
        }
        return TorchPolicy(
            self.seed ,
            behavior_spec ,
            self.trainer_settings.network_settings ,
            actor_cls,
            actor_kwargs ,
        )

    def get_policy(self,name_behavior_id:str ) ->Policy :
        return self.policy

    @staticmethod
    def get_trainer_name()-> str :
        return TRAINER_NAME
